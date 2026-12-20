// The Start/Stop lock for tracking: website recording here and screen capture in the Windows app. Pure logic, no browser
// calls, so it can be tested in Node.
//
// Tracking is ON from the moment the extension is installed (nothing is recorded until the Windows app says the user
// consented). Turning it OFF, turning it ON again, and signing out each need a code emailed to the signed-in account and
// checked by the server. There is ONE switch per account on the server, so this installation also follows a change made
// with a code from another browser. The saved value changes ONLY to what the server says after such a code: never because
// of a restart, an error or being offline.
//
// The server signs each state (a "receipt"). This file only keeps it and hands it on to the Windows app, which checks it.
//
// What is saved: on/off, when it changed, a random id for this installation, the account's email address, a token that
// opens only the lock's routes, the last receipt, and whether a code is being waited for. Never the password and never a code.

export const LOCK_KEY = "dlaLock";
export const ACTIONS = Object.freeze(["stop", "start", "sign_out"]);
const TARGET = { stop: "off", start: "on" };

export const OFFLINE_CODE = "The server cannot be reached, so no code can be checked. Nothing has changed.";
export const OFFLINE_SIGN_IN = "The server cannot be reached. Check your connection and try again.";
export const SIGN_IN_AGAIN = "Please sign in again.";
const SERVER_TROUBLE = "Something went wrong on the server. Nothing has changed.";
export const ACCOUNT_EXISTS = "An account with this email already exists. Sign in instead.";
export const BAD_NEW_ACCOUNT = "Check the email, and use a password of 8 to 128 characters.";
export const accountCreated = (email) => `Account created. The 6-digit codes will be sent to ${email}, so it must be correct. Now sign in.`;

/** The signed proof in a server answer, or null. */
function receiptIn(data) {
  const r = data?.receipt;
  return typeof r?.payload === "string" && typeof r?.signature === "string" ? { payload: r.payload, signature: r.signature } : null;
}

function waitText(seconds) {
  const s = Math.max(1, Math.ceil(Number(seconds) || 60));
  return s > 90 ? `Please wait ${Math.ceil(s / 60)} minutes before asking for another code.` : `Please wait ${s} seconds before asking for another code.`;
}

/**
 * @param {object} deps
 * @param {{get: (key: string) => Promise<object>, set: (values: object) => Promise<void>}} deps.storage
 * @param {ReturnType<import("./backend-client.js").createBackendClient>} deps.client
 * @param {(next: "on"|"off") => unknown} [deps.beforeChange]  awaited before a new on/off value is saved
 * @param {(next: "on"|"off") => unknown} [deps.onChange]      called after it is saved
 */
export function createTrackingLock({ storage, client, now = Date.now, newId = () => crypto.randomUUID(), beforeChange, onChange }) {
  async function load() {
    const saved = (await storage.get(LOCK_KEY))?.[LOCK_KEY] ?? {};
    return {
      tracking: saved.tracking === "off" ? "off" : "on", // nothing saved yet = just installed = on
      changedAt: saved.changedAt ?? null,
      installId: saved.installId ?? null,
      email: saved.email ?? null,
      token: saved.token ?? null,
      pending: saved.pending ?? null,
      receipt: saved.receipt ?? null,
    };
  }
  const save = (state) => storage.set({ [LOCK_KEY]: state });

  // One change after another, so two clicks can not overwrite each other's work.
  let queue = Promise.resolve();
  const serial = (task) => {
    const run = queue.then(task);
    queue = run.catch(() => {});
    return run;
  };

  /** The newest signed state from the server, or null. */
  async function receipt() {
    try { return (await load()).receipt; } catch { return null; }
  }

  /** True when website recording may run. If the saved value can not be read, nothing is recorded. */
  async function isOn() {
    try { return (await load()).tracking === "on"; } catch { return false; }
  }

  function toView(state, extra = {}) {
    const p = state.pending;
    return {
      tracking: state.tracking,
      changedAt: state.changedAt,
      email: state.email,
      signedIn: state.token !== null,
      pending: p ? { action: p.action, expiresAt: p.expiresAt } : null,
      ...extra,
    };
  }

  /** The one place where on/off changes: to what the server said after a code. Saves. */
  async function follow(state, next, changedAt, proof) {
    const changed = state.tracking !== next;
    if (changed) await beforeChange?.(next);
    state.tracking = next;
    if (changed) state.changedAt = changedAt;
    if (proof) state.receipt = proof;
    await save(state);
    if (changed) await onChange?.(next);
  }

  /** Follows the account's switch as a server answer describes it. */
  async function adopt(state, data) {
    if (data?.state !== "on" && data?.state !== "off") return;
    await follow(state, data.state, Date.parse(data.changed_at) || now(), receiptIn(data));
  }

  async function signedOut(state) {
    state.pending = null;
    state.email = null;
    state.token = null;
    await save(state); // on/off stays as it was
  }

  /**
   * Asks the server for the account's switch: another browser may have changed it, or it accepted a code whose answer
   * never arrived here. Offline or any error changes nothing.
   */
  async function refreshFromServer(state) {
    if (!state.token) return;
    const answer = await client.getState(state.token);
    const p = state.pending;
    if (answer.status === 401 && p?.action === "sign_out" && p.uncertain) return signedOut(state);
    if (!answer.ok) return;
    if (p?.uncertain && answer.data?.state === TARGET[p.action] && Date.parse(answer.data.changed_at) >= Date.parse(p.serverRequestedAt)) {
      state.pending = null;
    }
    await adopt(state, answer.data);
    await save(state);
  }

  function sync() {
    return serial(async () => {
      const state = await load();
      await refreshFromServer(state);
      return toView(state);
    });
  }

  function ensureSaved() {
    return serial(async () => {
      const state = await load();
      state.installId ??= newId();
      await save(state);
    });
  }

  function view() {
    return serial(async () => {
      const state = await load();
      await refreshFromServer(state);
      if (state.pending && now() > state.pending.expiresAt) {
        state.pending = null;
        await save(state);
      }
      return toView(state);
    });
  }

  function signIn(email, password) {
    return serial(async () => {
      const state = await load();
      const address = String(email ?? "").trim().toLowerCase();
      if (!address || !password) return toView(state, { error: "Enter your email and password." });
      if (state.email && state.email !== address) {
        return toView(state, { error: `This browser belongs to ${state.email}. Sign out with a code first.` });
      }
      state.installId ??= newId();
      const answer = await client.signIn(address, password, state.installId);
      if (answer.offline) return toView(state, { error: OFFLINE_SIGN_IN });
      if (answer.status === 401 || answer.status === 422) return toView(state, { error: "Incorrect email or password." });
      if (!answer.ok || typeof answer.data?.device_token !== "string") return toView(state, { error: SERVER_TROUBLE });
      state.email = answer.data.email;
      state.token = answer.data.device_token;
      state.pending = null;
      await save(state);
      await adopt(state, answer.data); // the account's switch, as the last accepted code left it
      return toView(state);
    });
  }

  /** Makes an account and nothing else: nothing is saved and nobody is signed in. */
  function register(email, password) {
    return serial(async () => {
      const state = await load();
      const address = String(email ?? "").trim().toLowerCase();
      if (!address || !password) return toView(state, { error: "Enter your email and password." });
      if (state.email && state.email !== address) {
        return toView(state, { error: `This browser belongs to ${state.email}. Sign out with a code first.` });
      }
      const answer = await client.register(address, password);
      if (answer.offline) return toView(state, { error: OFFLINE_SIGN_IN });
      if (answer.status === 409) return toView(state, { error: ACCOUNT_EXISTS });
      if (answer.status === 422) return toView(state, { error: BAD_NEW_ACCOUNT });
      if (answer.status !== 201) return toView(state, { error: SERVER_TROUBLE });
      return toView(state, { registered: address, notice: accountCreated(address) });
    });
  }

  function requestCode(action) {
    return serial(async () => {
      const state = await load();
      if (!ACTIONS.includes(action)) return toView(state, { error: SERVER_TROUBLE });
      if (!state.token) return toView(state, { error: SIGN_IN_AGAIN });
      const answer = await client.requestCode(state.token, action);
      if (answer.offline) return toView(state, { error: OFFLINE_CODE });
      if (answer.status === 401) {
        state.token = null;
        state.pending = null;
        await save(state);
        return toView(state, { error: SIGN_IN_AGAIN });
      }
      if (answer.status === 429) return toView(state, { error: waitText(answer.data?.detail?.retry_after) });
      if (answer.status === 503) return toView(state, { error: "Email is not set up on the server, so no code can be sent." });
      if (answer.status === 502) return toView(state, { error: "The email could not be sent. Try again." });
      if (!answer.ok) return toView(state, { error: SERVER_TROUBLE });
      const lifetime = Date.parse(answer.data?.expires_at) - Date.parse(answer.data?.requested_at);
      state.pending = {
        action,
        serverRequestedAt: answer.data?.requested_at,
        expiresAt: now() + (Number.isFinite(lifetime) ? lifetime : 600_000),
      };
      await save(state);
      return toView(state);
    });
  }

  function verify(code) {
    return serial(async () => {
      const state = await load();
      if (!state.pending) return toView(state, { error: "Ask for a code first." });
      if (!state.token) return toView(state, { error: SIGN_IN_AGAIN });
      const digits = String(code ?? "").replace(/\s+/g, "");
      if (!/^[0-9]{6}$/.test(digits)) return toView(state, { error: "The code is 6 digits." });
      const { action } = state.pending;
      const answer = await client.verify(state.token, action, digits);
      if (answer.offline) {
        state.pending.uncertain = true;
        await save(state);
        return toView(state, { error: OFFLINE_CODE });
      }
      if (answer.status === 401) {
        state.token = null;
        state.pending = null;
        await save(state);
        return toView(state, { error: SIGN_IN_AGAIN });
      }
      if (answer.status === 400) {
        const left = answer.data?.detail?.attempts_left;
        if (left === 0) {
          state.pending = null;
          await save(state);
          return toView(state, { error: "This code can not be used any more. Ask for a new one." });
        }
        return toView(state, { error: `That code is not right.${Number.isInteger(left) ? ` ${left} ${left === 1 ? "try" : "tries"} left.` : ""}` });
      }
      if (!answer.ok || (action !== "sign_out" && answer.data?.state !== TARGET[action])) return toView(state, { error: SERVER_TROUBLE });
      state.pending = null;
      if (action === "sign_out") await signedOut(state);
      else await follow(state, TARGET[action], now(), receiptIn(answer.data));
      return toView(state);
    });
  }

  function cancel() {
    return serial(async () => {
      const state = await load();
      state.pending = null;
      await save(state);
      return toView(state);
    });
  }

  /** A message from the extension's own popup or sign-in page. */
  function handle(message) {
    switch (message?.op) {
      case "view": return view();
      case "signIn": return signIn(message.email, message.password);
      case "register": return register(message.email, message.password);
      case "requestCode": return requestCode(message.action);
      case "verify": return verify(message.code);
      case "cancel": return cancel();
      default: return view();
    }
  }

  return { isOn, receipt, sync, ensureSaved, view, signIn, register, requestCode, verify, cancel, handle };
}

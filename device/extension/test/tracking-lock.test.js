// The Start/Stop lock: it changes only after the server accepts an emailed code. Fake storage and a fake server; no browser.
import { test } from "node:test";
import assert from "node:assert/strict";
import { createTrackingLock, LOCK_KEY, OFFLINE_CODE, OFFLINE_SIGN_IN, SIGN_IN_AGAIN, ACCOUNT_EXISTS, BAD_NEW_ACCOUNT, accountCreated } from "../tracking-lock.js";
import { createBackendClient, API_BASE } from "../backend-client.js";
import { describeLock } from "../lock-view.js";

const EMAIL = "ali@example.com"; // made up, like every value here
const PASSWORD = "test-password-1";
const CODE = "042137";

const REGISTER_URL = API_BASE.replace(/\/tracking$/, "/auth/register");

/** A small stand-in for the server: it knows one account and one code at a time. */
function fakeServer() {
  const server = {
    offline: false,
    loseAnswer: false, // the request arrives, the answer does not
    state: "on",
    changedAt: "2026-12-13T08:00:00Z",
    token: "device-token-1",
    code: null,
    attempts: 0,
    calls: [],
    next429: null,
    status503: false,
    clock: Date.parse("2026-12-13T10:00:00Z"),
  };
  const answer = (status, data) => ({ ok: status < 300, status, json: async () => data });
  // What the real server answers: the account's switch and its signed receipt (the signature here is just text).
  const current = () => ({
    state: server.state,
    changed_at: server.changedAt,
    receipt: { payload: `dla-switch-v1|account|${server.state}|${Date.parse(server.changedAt)}`, signature: "signed" },
  });
  server.fetch = async (url, init) => {
    const path = url.slice(API_BASE.length);
    const body = init.body ? JSON.parse(init.body) : null;
    server.calls.push({ path, body, auth: init.headers.Authorization });
    if (server.offline) throw new TypeError("Failed to fetch");
    if (url === REGISTER_URL) {
      server.registerInit = init;
      return answer(server.registerStatus ?? 201, server.registerStatus ? { detail: "no" } : { id: "1", email: body.email, plan: "free" });
    }
    if (path === "/sign-in") {
      if (body.email !== EMAIL || body.password !== PASSWORD) return answer(401, { detail: "Incorrect email or password" });
      return answer(200, { device_token: server.token, email: EMAIL, ...current() });
    }
    if (init.headers.Authorization !== `Bearer ${server.token}`) return answer(401, { detail: "Not authenticated" });
    if (path === "/state") return answer(200, current());
    if (path === "/codes") {
      if (server.status503) return answer(503, { detail: "no email" });
      if (server.next429) return answer(429, { detail: { retry_after: server.next429 } });
      server.code = { value: CODE, action: body.action };
      server.attempts = 0;
      return answer(202, { requested_at: new Date(server.clock).toISOString(), expires_at: new Date(server.clock + 600_000).toISOString(), resend_after_seconds: 60 });
    }
    if (path === "/verify") {
      if (!server.code || server.code.action !== body.action) return answer(400, { detail: { attempts_left: 0 } });
      if (body.code !== server.code.value) return answer(400, { detail: { attempts_left: 5 - ++server.attempts } });
      server.code = null;
      if (body.action !== "sign_out") {
        server.state = body.action === "stop" ? "off" : "on";
        server.changedAt = new Date(server.clock + 1000).toISOString();
      } else server.token = "revoked";
      if (server.loseAnswer) throw new TypeError("connection reset");
      return answer(200, current());
    }
    return answer(404, {});
  };
  return server;
}

function setup({ saved = {}, server = fakeServer(), now = { value: Date.parse("2026-12-13T15:00:00Z") } } = {}) {
  const stored = structuredClone(saved);
  const changes = [];
  const storage = {
    get: async (key) => (key in stored ? { [key]: structuredClone(stored[key]) } : {}),
    set: async (values) => { Object.assign(stored, structuredClone(values)); },
  };
  const lock = createTrackingLock({
    storage,
    client: createBackendClient({ fetchFn: server.fetch }),
    now: () => now.value,
    newId: () => "11111111-1111-4111-8111-111111111111",
    beforeChange: (next) => changes.push(`before ${next}`),
    onChange: (next) => changes.push(`after ${next}`),
  });
  return { lock, stored, server, changes, now, storage };
}

async function signedIn(options) {
  const t = setup(options);
  await t.lock.signIn(EMAIL, PASSWORD);
  return t;
}

async function stopped(options) {
  const t = await signedIn(options);
  await t.lock.requestCode("stop");
  await t.lock.verify(CODE);
  return t;
}

// ---- automatic start and saving ----------------------------------------------------------------------------------------

test("just installed: website recording is on, without sign-in and without asking the server anything", async () => {
  const t = setup();
  await t.lock.ensureSaved();
  assert.equal(await t.lock.isOn(), true);
  assert.equal(t.stored[LOCK_KEY].tracking, "on");
  assert.equal(t.server.calls.length, 0);
});

test("off stays off after the worker or the browser restarts, also without the server", async () => {
  const first = await stopped();
  const calls = first.server.calls.length;
  const again = setup({ saved: first.stored, server: first.server });
  await again.lock.ensureSaved();
  assert.equal(await again.lock.isOn(), false);
  assert.equal(first.server.calls.length, calls); // starting up asks the server nothing
  first.server.offline = true;
  assert.equal((await again.lock.view()).tracking, "off");
  assert.equal((await again.lock.sync()).tracking, "off");
});

test("if the saved value can not be read, nothing is recorded", async () => {
  const lock = createTrackingLock({ storage: { get: async () => { throw new Error("broken"); }, set: async () => {} }, client: createBackendClient({ fetchFn: fakeServer().fetch }) });
  assert.equal(await lock.isOn(), false);
});

test("signing in takes the account's switch, as the last accepted code left it", async () => {
  const server = fakeServer();
  server.state = "off";
  const t = await signedIn({ server });
  assert.equal(await t.lock.isOn(), false);
  assert.deepEqual(t.changes, ["before off", "after off"]);
  assert.equal((await t.lock.receipt()).payload.split("|")[2], "off");
});

test("a change made with a code in another browser is followed, with its receipt", async () => {
  const t = await signedIn();
  t.server.state = "off";
  t.server.changedAt = "2026-12-13T11:00:00Z";
  assert.equal((await t.lock.sync()).tracking, "off");
  assert.equal(await t.lock.isOn(), false);
  assert.equal(t.stored[LOCK_KEY].changedAt, Date.parse("2026-12-13T11:00:00Z"));
  assert.equal((await t.lock.receipt()).payload, `dla-switch-v1|account|off|${Date.parse("2026-12-13T11:00:00Z")}`);
});

test("without signing in the server is not asked for the switch", async () => {
  const t = setup();
  await t.lock.sync();
  assert.equal(t.server.calls.length, 0);
  assert.equal(await t.lock.receipt(), null);
});

test("the password is never saved, and only the address and a token are kept", async () => {
  const t = await signedIn();
  const saved = JSON.stringify(t.stored);
  assert.ok(!saved.includes(PASSWORD));
  assert.equal(t.stored[LOCK_KEY].email, EMAIL);
  assert.equal(t.stored[LOCK_KEY].token, "device-token-1");
});

test("a wrong password signs nobody in", async () => {
  const t = setup();
  const view = await t.lock.signIn(EMAIL, "wrong-password");
  assert.equal(view.signedIn, false);
  assert.match(view.error, /Incorrect email or password/);
});

// ---- stop and start ----------------------------------------------------------------------------------------------------

test("stop needs the emailed code: asking for it changes nothing", async () => {
  const t = await signedIn();
  const view = await t.lock.requestCode("stop");
  assert.equal(view.tracking, "on");
  assert.equal(view.pending.action, "stop");
  assert.deepEqual(t.changes, []);
});

test("the right code stops, a new code starts again, and the hooks run around each change", async () => {
  const t = await stopped();
  assert.equal(await t.lock.isOn(), false);
  await t.lock.requestCode("start");
  assert.equal(await t.lock.isOn(), false); // asking is not starting
  await t.lock.verify(CODE);
  assert.equal(await t.lock.isOn(), true);
  assert.deepEqual(t.changes, ["before off", "after off", "before on", "after on"]);
});

test("a wrong code changes nothing and says how many tries are left", async () => {
  const t = await signedIn();
  await t.lock.requestCode("stop");
  const view = await t.lock.verify("000000");
  assert.equal(view.tracking, "on");
  assert.match(view.error, /4 tries left/);
  assert.equal(view.pending.action, "stop");
});

test("after the last wrong try the code box is closed", async () => {
  const t = await signedIn();
  await t.lock.requestCode("stop");
  let view;
  for (let i = 0; i < 5; i++) view = await t.lock.verify("000000");
  assert.equal(view.pending, null);
  assert.equal(view.tracking, "on");
});

test("the code is never saved", async () => {
  const t = await signedIn();
  await t.lock.requestCode("stop");
  await t.lock.verify("987651");
  assert.ok(!JSON.stringify(t.stored).includes("987651")); // a wrong code, while the box is still open
  await t.lock.verify(CODE);
  assert.ok(!JSON.stringify(t.stored).includes(CODE));
});

test("something that is not 6 digits is not sent", async () => {
  const t = await signedIn();
  await t.lock.requestCode("stop");
  const before = t.server.calls.length;
  for (const bad of ["12345", "abcdef", ""]) assert.match((await t.lock.verify(bad)).error, /6 digits/);
  assert.equal(t.server.calls.length, before);
});

test("without signing in there is no code and no change", async () => {
  const t = setup();
  const view = await t.lock.requestCode("stop");
  assert.equal(view.error, SIGN_IN_AGAIN);
  assert.equal(await t.lock.isOn(), true);
  assert.equal(t.server.calls.length, 0);
});

test("the cooldown and a server without email are explained, and nothing changes", async () => {
  const t = await signedIn();
  t.server.next429 = 42;
  assert.match((await t.lock.requestCode("stop")).error, /42 seconds/);
  t.server.next429 = null;
  t.server.status503 = true;
  assert.match((await t.lock.requestCode("stop")).error, /Email is not set up/);
  assert.equal(await t.lock.isOn(), true);
});

// ---- offline -----------------------------------------------------------------------------------------------------------

test("offline, neither stop nor start can happen, and the value stays as it is", async () => {
  const on = await signedIn();
  on.server.offline = true;
  assert.equal((await on.lock.requestCode("stop")).error, OFFLINE_CODE);
  assert.equal(await on.lock.isOn(), true);

  const off = await stopped();
  off.server.offline = true;
  assert.equal((await off.lock.requestCode("start")).error, OFFLINE_CODE);
  assert.equal(await off.lock.isOn(), false);
});

test("offline sign-in says so", async () => {
  const t = setup();
  t.server.offline = true;
  assert.equal((await t.lock.signIn(EMAIL, PASSWORD)).error, OFFLINE_SIGN_IN);
});

test("going offline after the code was emailed: nothing changes, and the code still works later", async () => {
  const t = await signedIn();
  await t.lock.requestCode("stop");
  t.server.offline = true;
  assert.equal((await t.lock.verify(CODE)).error, OFFLINE_CODE);
  assert.equal(await t.lock.isOn(), true);
  assert.equal((await t.lock.view()).tracking, "on");
  t.server.offline = false;
  assert.equal((await t.lock.verify(CODE)).tracking, "off");
});

test("if the server accepted the code but the answer was lost, the accepted change is picked up", async () => {
  const t = await signedIn();
  await t.lock.requestCode("stop");
  t.server.loseAnswer = true;
  assert.equal((await t.lock.verify(CODE)).tracking, "on");
  t.server.loseAnswer = false;
  const view = await t.lock.view();
  assert.equal(view.tracking, "off");
  assert.equal(view.pending, null);
});

test("a code that never arrived is still waiting, even while the switch follows the server", async () => {
  const t = await signedIn();
  await t.lock.requestCode("stop");
  t.server.offline = true;
  await t.lock.verify(CODE); // never arrived
  t.server.offline = false;
  t.server.state = "off"; // switched earlier with another code, not the one being waited for
  t.server.changedAt = "2026-12-13T09:00:00Z";
  const view = await t.lock.view();
  assert.equal(view.tracking, "off");
  assert.equal(view.pending.action, "stop");
});

test("a code box that has expired closes", async () => {
  const t = await signedIn();
  await t.lock.requestCode("stop");
  t.now.value += 600_001;
  assert.equal((await t.lock.view()).pending, null);
});

test("cancel closes the code box and changes nothing", async () => {
  const t = await signedIn();
  await t.lock.requestCode("stop");
  const view = await t.lock.cancel();
  assert.equal(view.pending, null);
  assert.equal(view.tracking, "on");
});

// ---- the account -------------------------------------------------------------------------------------------------------

test("another account can not be signed in over the first one", async () => {
  const t = await signedIn();
  const before = t.server.calls.length;
  const view = await t.lock.signIn("someone-else@example.com", PASSWORD);
  assert.match(view.error, /Sign out with a code first/);
  assert.equal(view.email, EMAIL);
  assert.equal(t.server.calls.length, before);
});

test("signing out needs a code, and leaves recording as it was", async () => {
  const t = await stopped();
  await t.lock.requestCode("sign_out");
  assert.equal((await t.lock.view()).signedIn, true);
  const view = await t.lock.verify(CODE);
  assert.equal(view.signedIn, false);
  assert.equal(view.email, null);
  assert.equal(view.tracking, "off");
});

test("a token the server no longer accepts asks to sign in again as the same account, and changes nothing", async () => {
  const t = await stopped();
  t.server.token = "replaced-by-a-password-reset";
  const view = await t.lock.requestCode("start");
  assert.equal(view.error, SIGN_IN_AGAIN);
  assert.equal(view.signedIn, false);
  assert.equal(view.email, EMAIL);
  assert.equal(view.tracking, "off");
});

// ---- what the popup shows ----------------------------------------------------------------------------------------------

const time = () => "14:00";

test("popup: signed out, signed in, waiting for a code, stopped", () => {
  const out = describeLock({ tracking: "on", signedIn: false, email: null }, time);
  assert.deepEqual([out.state, out.showSignIn, out.toggle, out.showSignOut], ["Tracking is ON.", true, null, false]);
  const on = describeLock({ tracking: "on", signedIn: true, email: EMAIL, pending: null }, time);
  assert.deepEqual(on.toggle, { action: "stop", label: "Stop" });
  const waiting = describeLock({ tracking: "on", signedIn: true, email: EMAIL, pending: { action: "stop" } }, time);
  assert.equal(waiting.toggle, null);
  assert.match(waiting.code.help, /stop tracking.*ali@example\.com/);
  const off = describeLock({ tracking: "off", changedAt: 1, signedIn: true, email: EMAIL, pending: null }, time);
  assert.equal(off.state, "Tracking is OFF since 14:00.");
  assert.deepEqual(off.toggle, { action: "start", label: "Start" });
});

// ---- creating an account -----------------------------------------------------------------------------------------------

const NEW_PASSWORD = "brand-new-password-1";

test("creating an account does not sign in, saves nothing, and says where the codes go", async () => {
  const t = setup();
  const view = await t.lock.handle({ op: "register", email: "  Ali@Example.com ", password: NEW_PASSWORD });
  assert.equal(view.registered, EMAIL);
  assert.equal(view.notice, accountCreated(EMAIL));
  assert.match(view.notice, /codes will be sent to ali@example\.com, so it must be correct/);
  assert.equal(view.signedIn, false);
  assert.equal(view.error, undefined);
  assert.deepEqual(t.stored, {});
  assert.equal(t.server.calls.length, 1); // no sign-in followed
});

test("only the email and password are sent, to the auth path, with the same settings as the other calls", async () => {
  const t = setup();
  await t.lock.register(EMAIL, NEW_PASSWORD);
  assert.equal(REGISTER_URL, "https://dla-backend-26v5.onrender.com/api/v1/auth/register");
  assert.deepEqual(t.server.calls[0].body, { email: EMAIL, password: NEW_PASSWORD });
  const init = t.server.registerInit;
  assert.deepEqual([init.method, init.credentials, init.redirect, init.cache], ["POST", "omit", "error", "no-store"]);
  assert.deepEqual(init.headers, { "Content-Type": "application/json" });
  assert.ok(init.signal instanceof AbortSignal);
});

for (const [status, message] of [[409, ACCOUNT_EXISTS], [422, BAD_NEW_ACCOUNT], [500, "Something went wrong on the server. Nothing has changed."], [503, "Something went wrong on the server. Nothing has changed."]]) {
  test(`creating an account: a ${status} answer is explained and nothing is saved`, async () => {
    const t = setup();
    t.server.registerStatus = status;
    const view = await t.lock.register(EMAIL, NEW_PASSWORD);
    assert.equal(view.error, message);
    assert.equal(view.registered, undefined);
    assert.deepEqual(t.stored, {});
  });
}

test("creating an account offline says the server cannot be reached", async () => {
  const t = setup();
  t.server.offline = true;
  assert.equal((await t.lock.register(EMAIL, NEW_PASSWORD)).error, OFFLINE_SIGN_IN);
  assert.deepEqual(t.stored, {});
});

test("a browser that belongs to an account sends nothing for another one", async () => {
  const t = await signedIn();
  const before = t.server.calls.length;
  const view = await t.lock.register("someone-else@example.com", NEW_PASSWORD);
  assert.match(view.error, /Sign out with a code first/);
  assert.equal(view.email, EMAIL);
  assert.equal(t.server.calls.length, before);
});

test("the password of a new account is never stored or returned", async () => {
  for (const status of [undefined, 409]) {
    const t = await signedIn();
    t.server.registerStatus = status;
    const view = await t.lock.register(EMAIL, NEW_PASSWORD);
    assert.ok(!JSON.stringify(t.stored).includes(NEW_PASSWORD));
    assert.ok(!JSON.stringify(view).includes(NEW_PASSWORD));
  }
});

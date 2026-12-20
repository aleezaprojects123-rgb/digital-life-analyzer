// Talks to the Digital Life Analyzer server, ONLY for the Start/Stop lock: create an account, sign in, ask for a code by
// email, check a code.
// Nothing about websites, tabs or time is ever sent here. Nothing here is logged.

export const API_BASE = "https://dla-backend-26v5.onrender.com/api/v1/tracking"; // the live server (also named in manifest.json host_permissions)
const TIMEOUT_MS = 15_000; // the server is sending an email while we wait

export function createBackendClient({ fetchFn = (...a) => fetch(...a), base = API_BASE } = {}) {
  const authBase = base.replace(/\/tracking$/, "/auth"); // accounts are made next to the lock's routes, not under them

  /** @returns {Promise<{ok: boolean, offline: boolean, status: number, data: any}>} never throws */
  async function call(method, path, { token, body, root = base } = {}) {
    let response;
    try {
      response = await fetchFn(`${root}${path}`, {
        method,
        cache: "no-store",
        credentials: "omit",
        redirect: "error",
        headers: {
          ...(body ? { "Content-Type": "application/json" } : {}),
          ...(token ? { Authorization: `Bearer ${token}` } : {}),
        },
        ...(body ? { body: JSON.stringify(body) } : {}),
        signal: AbortSignal.timeout(TIMEOUT_MS),
      });
    } catch {
      return { ok: false, offline: true, status: 0, data: null };
    }
    let data = null;
    try { data = await response.json(); } catch { /* no readable answer */ }
    return { ok: response.ok, offline: false, status: response.status, data };
  }

  return {
    register: (email, password) => call("POST", "/register", { root: authBase, body: { email, password } }),
    signIn: (email, password, installId) => call("POST", "/sign-in", { body: { email, password, install_id: installId } }),
    getState: (token) => call("GET", "/state", { token }),
    requestCode: (token, action) => call("POST", "/codes", { token, body: { action } }),
    verify: (token, action, code) => call("POST", "/verify", { token, body: { action, code } }),
  };
}

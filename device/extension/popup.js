// Shows "N events this session" only while the agent says recording is allowed.
// In every other case (no agent, no consent, paused, stopped, any error) it says nothing is being recorded.
// It also has the Start/Stop buttons. Every decision is made by the background worker and the server.
import { describeLock } from "./lock-view.js";

const byId = (id) => document.getElementById(id);
const message = byId("message");

// Tell the background worker the popup is open. Opening a popup takes the focus from the browser window; without this
// the worker would read that as "browser left" and end the current page's period each time the popup is opened.
// The connection closes by itself when the popup closes. Nothing is sent over it.
chrome.runtime.connect({ name: "dla-popup" });

function showSummary() {
  chrome.runtime.sendMessage({ type: "dla-summary" }).then(
    (reply) => {
      if (reply && reply.recording === true && Number.isInteger(reply.eventCount)) {
        message.textContent = reply.eventCount === 1 ? "1 event this session." : `${reply.eventCount} events this session.`;
      } else {
        message.textContent = "Nothing is being recorded.";
      }
    },
    () => { /* leave the default text */ },
  );
}

let waitingFor = null; // the action the code box is for

function render(view) {
  const ui = describeLock(view);
  byId("lock-state").textContent = ui.state;
  byId("sign-in-help").textContent = ui.signInHelp;
  byId("sign-in-help").hidden = !ui.showSignIn;
  byId("sign-in").hidden = !ui.showSignIn;
  byId("toggle").hidden = !ui.toggle;
  byId("toggle").textContent = ui.toggle?.label ?? "";
  byId("toggle").dataset.action = ui.toggle?.action ?? "";
  byId("code-form").hidden = !ui.code;
  byId("code-help").textContent = ui.code?.help ?? "";
  byId("error").textContent = ui.error;
  byId("account").textContent = ui.account;
  byId("sign-out").hidden = !ui.showSignOut;
  waitingFor = ui.code?.action ?? null;
}

let busy = false;
async function lock(request) {
  if (busy) return; // one click at a time
  busy = true;
  try {
    render(await chrome.runtime.sendMessage({ type: "dla-lock", ...request }));
    showSummary();
  } catch {
    byId("error").textContent = "Something went wrong. Nothing has changed.";
  } finally {
    busy = false;
  }
}

byId("sign-in").addEventListener("click", () => chrome.runtime.openOptionsPage());
byId("toggle").addEventListener("click", () => lock({ op: "requestCode", action: byId("toggle").dataset.action }));
byId("sign-out").addEventListener("click", () => lock({ op: "requestCode", action: "sign_out" }));
byId("resend").addEventListener("click", () => lock({ op: "requestCode", action: waitingFor }));
byId("cancel").addEventListener("click", () => lock({ op: "cancel" }));
byId("code-form").addEventListener("submit", (event) => {
  event.preventDefault();
  const code = byId("code").value;
  byId("code").value = "";
  lock({ op: "verify", code });
});

showSummary();
lock({ op: "view" });

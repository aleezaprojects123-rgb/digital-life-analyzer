// What the popup shows for the Start/Stop lock. Pure, so it can be tested in Node.

const PURPOSE = { stop: "stop website recording", start: "start website recording", sign_out: "sign out" };

export function describeLock(view, formatTime = (ms) => new Date(ms).toLocaleString()) {
  const off = view?.tracking === "off";
  const signedIn = view?.signedIn === true;
  const pending = signedIn ? view.pending : null;
  const state = off
    ? `Website recording is OFF${view.changedAt ? ` since ${formatTime(view.changedAt)}` : ""}.`
    : "Website recording is ON.";
  return {
    state,
    error: view?.error ?? "",
    showSignIn: !signedIn,
    signInHelp: signedIn
      ? ""
      : view?.email
        ? `Sign in again as ${view.email} to ${off ? "start" : "stop"} website recording.`
        : "Sign in to stop or start website recording.",
    toggle: signedIn && !pending ? { action: off ? "start" : "stop", label: off ? "Start" : "Stop" } : null,
    code: pending
      ? { action: pending.action, help: `To ${PURPOSE[pending.action]}, enter the 6-digit code emailed to ${view.email}.` }
      : null,
    showSignOut: signedIn && !pending,
    account: signedIn ? `Signed in as ${view.email}` : "",
  };
}

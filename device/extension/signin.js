// The sign-in page. It only hands what was typed to the background worker, and empties the password field at once.
const form = document.getElementById("form");
const email = document.getElementById("email");
const password = document.getElementById("password");
const result = document.getElementById("result");

function show(view) {
  if (view?.signedIn) {
    form.hidden = true;
    result.textContent = `Signed in as ${view.email}. Use the extension's button to stop or start website recording.`;
    return;
  }
  form.hidden = false;
  if (view?.email && !email.value) email.value = view.email;
  result.textContent = view?.error ?? "";
}

form.addEventListener("submit", async (event) => {
  event.preventDefault();
  const request = { type: "dla-lock", op: "signIn", email: email.value, password: password.value };
  password.value = "";
  result.textContent = "Signing in...";
  try {
    show(await chrome.runtime.sendMessage(request));
  } catch {
    result.textContent = "Something went wrong. Try again.";
  }
});

chrome.runtime.sendMessage({ type: "dla-lock", op: "view" }).then(show, () => {});

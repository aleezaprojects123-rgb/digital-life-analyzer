// The sign-in page. It only hands what was typed to the background worker, and empties the password fields at once.
// It can also create an account; that does not sign in.
const form = document.getElementById("form");
const email = document.getElementById("email");
const password = document.getElementById("password");
const result = document.getElementById("result");
const email2 = document.getElementById("email2");
const password2 = document.getElementById("password2");
const title = document.getElementById("title");
const submit = document.getElementById("submit");
const mode = document.getElementById("mode");
let creating = false;

function setMode(create) {
  creating = create;
  title.textContent = submit.textContent = create ? "Create account" : "Sign in";
  mode.textContent = create ? "Sign in" : "Create account";
  for (const [id, input] of [["email2-row", email2], ["password2-row", password2]]) {
    document.getElementById(id).hidden = !create;
    input.disabled = !create; // a hidden field must not block the form
    input.value = "";
  }
  password.value = "";
  password.autocomplete = create ? "new-password" : "current-password";
  // The server's rule for a new password. Signing in accepts whatever the account has.
  if (create) {
    password.minLength = 8;
    password.maxLength = 128;
  } else {
    password.removeAttribute("minlength");
    password.removeAttribute("maxlength");
  }
  result.textContent = "";
}

function show(view) {
  if (view?.signedIn) {
    if (creating) setMode(false);
    form.hidden = true;
    mode.hidden = true;
    result.textContent = `Signed in as ${view.email}. Use the extension's button to stop or start tracking.`;
    return;
  }
  form.hidden = false;
  mode.hidden = false;
  if (view?.registered) { // created, not signed in: back to Sign in with the address filled in
    setMode(false);
    email.value = view.registered;
    result.textContent = view.notice;
    return;
  }
  if (view?.email && !email.value) email.value = view.email;
  result.textContent = view?.error ?? "";
}

form.addEventListener("submit", async (event) => {
  event.preventDefault();
  const request = { type: "dla-lock", op: creating ? "register" : "signIn", email: email.value, password: password.value };
  const again = { email: email2.value, password: password2.value };
  password.value = "";
  password2.value = "";
  if (creating) {
    const same = (address) => address.trim().toLowerCase();
    if (same(request.email) !== same(again.email)) {
      result.textContent = "The two email addresses do not match.";
      return;
    }
    if (request.password !== again.password) {
      result.textContent = "The two passwords do not match.";
      return;
    }
  }
  result.textContent = creating ? "Creating your account..." : "Signing in...";
  try {
    show(await chrome.runtime.sendMessage(request));
  } catch {
    result.textContent = "Something went wrong. Try again.";
  }
});

mode.addEventListener("click", () => setMode(!creating));

chrome.runtime.sendMessage({ type: "dla-lock", op: "view" }).then(show, () => {});

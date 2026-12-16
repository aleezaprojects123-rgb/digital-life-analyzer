# Digital Life Analyzer: project rules

University team project (Windows only). Two people: Aleeza owns `device/`, Fatima owns `cloud/`. `contracts/` is shared and needs both approvals.

## What we are building
- A **Chrome/Edge extension (Manifest V3)**: the collector for websites. It logs the active website, with start, end and duration, and counts content items where they can be told apart reliably. It records websites by itself once consent is given; stopping it, and starting it again, each need a 6-digit code emailed to the signed-in account.
- A background Windows agent written in **C# (.NET 10)**, tray icon only. It checks consent, receives the extension's events on `127.0.0.1`, stamps the recording session, optionally adds the title and artist that the Windows media controls show for a playing browser tab, and stores the events.
- **Screen capture (on since 10 Dec 2026):** while tracking is on, the agent also screenshots the window in front every few seconds, reads it with Windows OCR, and labels it with rules. The screenshot and the text stay in memory and are never saved. Only an activity period is stored: category, program name, start and end, whether media was playing, and how strong the evidence was (`contracts/activity-period.schema.json`).
- **Tracking gaps:** the agent records when tracking was off (stopped with a code, app ended unexpectedly, extension not answering while Chrome or Edge is open), shows it in reports, keeps it 30 days (`contracts/tracking-gap.schema.json`). To notice a silent extension it checks whether Chrome or Edge has a window open.
- The flow is: Chrome extension -> C# agent -> local SQLite database (events use the schema in `contracts/event-schema.md`; activity periods have their own table; both kept 30 days) -> analytics / UI. Activity periods are shown separately and never added to website totals. There is no idle tracking.
- An on-device AI model (ONNX Runtime) labels website time as Study, Work, Entertainment, Social Media or Other, with a confidence score. Low confidence becomes "Other". A rule-based fallback works if the model is off. Activity periods use their own nine categories, rules only.
- Only encrypted daily summaries (`contracts/summary-format.md`) go to the cloud. Never raw events, screenshots, screen or page text, or window titles. The one other thing that leaves the PC is the Start/Stop lock's account traffic: email and password to sign in, then on/off state and code requests. No activity goes with it.
- Cloud side (Fatima): FastAPI + PostgreSQL, React dashboard, Stripe test mode.

## Hard rules
- Screenshots and OCR text are processed in memory only: never written to disk, the database or a log, never uploaded.
- Nothing is captured without consent to the current consent text, while tracking is stopped, or while the PC is locked. Excluded programs are never screenshotted.
- If what is read or stored changes, update `ConsentText` and raise its version first, so everyone is asked again.
- No keystroke logging. The extension never records private windows (screen capture cannot tell them apart, and the consent text says so).
- Raw events, activity periods and tracking gaps stay on the PC. Recording must work offline (Stop and Start need the server: offline, nothing changes).
- **One switch** (needs both teammates' approval, 16 Dec 2026): website recording and screen capture are stopped and started together, only after the server accepts an emailed code. The server signs the new state, the extension carries that receipt to the agent, and the agent checks the signature with the public key built into it. When the server cannot be reached, nothing can be stopped or started. The tray has no pause and no Quit: without a code the agent can only be ended in Task Manager or by uninstalling (Windows sign-out and shutdown also end it). Codes are stored only as hashes and never logged.
- The extension skips hidden sites before anything is read (screen capture cannot).
- Tracking must stay light: low CPU and memory.
- The agent must be packaged as a normal `.exe` that starts with Windows; users never run code.

## Working rules
- Aleeza and Fatima commit directly to main, only inside their own folder (device/ for Aleeza, cloud/ for Fatima), and run git pull before every push. Never force-push. Changes to contracts/ go through a pull request and need the other person's approval. Proposed by Aleeza on 27 Oct 2026; Fatima to confirm.
- Only edit your own folder. Contract changes go in `contracts/`.
- Do one task at a time, explain each file briefly, and say how to run and test it.
- Do not launch Edge or Chrome and do not use mouse or keyboard automation on the user's PC. Test with node tests, .NET tests and static checks only, and give manual steps for anything that needs a real browser.

## Rules from the PRD (fixed)
1. All events come from the browser extension and share one schema (`contracts/event-schema.md`) (F1). *(Changed: screen capture produces activity periods, a separate record that is not an event and is not merged with events.)*
2. Events are stored only on the PC in SQLite, auto-deleted after 30 days, and survive restarts (F4).
3. *(Removed: idle time is no longer measured. A period counts as the time the page was in front.)*
4. Every label has a category (Study, Work, Entertainment, Social Media, Other) and a confidence. Low confidence falls back to uncertain `Other` (F6). *(Changed 10 Dec 2026: the "no screenshots or OCR" part was dropped; see rule 5.)*
5. *(Changed 10 Dec 2026.)* No keystroke logging. Screenshots and the text read from them are used only in memory on the device, never stored and never uploaded (only the label and program name are kept).
6. Hidden sites are skipped by the extension before anything is read (F7). *(Gap: screen capture does not know about hidden sites.)*
7. Only encrypted summaries leave the PC, never raw events, screenshots or page text (F8). *(Changed 13 Dec 2026: signing in for the Start/Stop lock also sends the account's email, password and on/off state; no activity.)*

## Team decisions (agreed 26 Oct 2026, not in the PRD)
1. **URL:** the extension stores a sanitized URL: scheme, domain and path only. Query string and fragment are always removed. Long random-looking path segments and known sensitive patterns (reset or login tokens, session ids, email or account ids) are masked with `*`. Cleaning happens inside the extension before anything is sent. The URL stays on the PC and is never synced. `domain` is kept too, and reports use `domain`.
2. *(Removed: idle and presence were decided by the Windows agent, which no longer collects anything.)*
3. *(Removed: overlap between extension and agent events. There are no agent events.)*
4. **Other:** `Other` with `uncertain: true` is a last resort, used only when the activity cannot reasonably be identified from the available context.
5. **Categorization:** use all available context (domain, URL, permitted title, on-device page or media text, time of day) instead of basic guesses. If the model is off, rules fill the category with `label_source: "rules"`.
6. **Hidden sites:** no event is recorded at all.
7. **Private/incognito windows:** the extension records nothing. *(Changed 10 Dec 2026: screen capture reads them like any other window, because it cannot tell them apart.)*
8. **Privacy:** the extension never reads message bodies, inboxes, DMs, input fields or typed text. Mask sensitive titles. *(Changed 10 Dec 2026: screen capture reads whatever is visible, including these, in memory only; programs can be excluded in `excluded-apps.json`.)*
9. **Extension distribution:** one shared extension codebase, released through the official stores only. Order: build and test unpacked in Edge and the agent; publish to Microsoft Edge Add-ons as Hidden; test the store build with the Windows agent (consent, communication, tracking); then make it public. Then prepare Chrome from the same code, pay the one-time Chrome Web Store fee, submit with icons, screenshots, description, privacy policy URL, permission justifications and data-use disclosures, and publish after approval. Users install the DLA Windows app, complete consent and setup, then install the extension from the official store. No unofficial install instructions for end users. Unpacked loading is developer-only. A hosted privacy policy page is required before submission. The store release is after the 15-day sprint; the demo uses the unpacked extension.
10. **Start/Stop lock (13 Dec 2026):** asked for by the teacher. *(Changed 16 Dec 2026, needs both teammates' approval: it covers website recording and screen capture with one switch per account, and the tray pause and Quit were removed.)* Removing or disabling the extension cannot be prevented; it shows up as a tracking gap.

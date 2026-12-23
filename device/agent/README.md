# DLA Windows agent (C# / .NET 10)

## Current state: consent window, tray and status endpoint, no tracking yet

What the program does today:

1. **Only one copy runs.** A second copy that starts exits quietly, so two tray icons (or two consent windows) can never appear.
2. **First start (nothing saved):** it shows the **consent window**: a title, the scrollable terms and privacy text, an **unticked** checkbox "I have read and agree", and two buttons. **Accept stays disabled until the box is ticked.** There is no default button, so pressing Enter never accepts.
3. **Decline, the X, Alt+F4 or Esc:** counts as **Decline**. The program exits with **no tray icon**, no process left, and writes **nothing**: no file, no folder, no log line.
4. **Accept:** saves your consent and then **creates the tray icon** and keeps running in the tray with no window.
5. **Next start with a valid saved consent:** no consent window; the tray icon is created straight away.

The tray icon is created **only by `AgentHost`, and only after the consent gate says yes**. It is never created at start-up.

**Tray menu** (right-click the icon; Windows may keep new icons in the hidden-icons panel behind the `^` arrow):

| Item | What it does today |
|---|---|
| **Open dashboard** | Opens `http://127.0.0.1:49721/` (built from the port constant `AgentLinkConfig.DefaultPort`, never a copy of the number) in your **default browser**. It is greyed out, and says why, unless the agent's link is up **and** the dashboard files are there: **"Open dashboard (not running)"** when the link did not start (for example another program holds the port, so the browser is never sent to someone else's page), **"Open dashboard (files not found)"** when `ui\index.html` is not in the `ui` folder next to `Dla.Agent.exe`. It looks again every time the menu opens, and again at the click, so copying the `ui` folder in needs no restart. A browser that cannot be started gives one line in `agent.log` (the kind of error only) and nothing else. |

There is **no pause and no Quit**. The icon is coloured while tracking is on and grey while it is stopped. Without a code the program can only be ended in **Task Manager** or by uninstalling it; Windows sign-out and shutdown also end it. A developer can end a `dotnet run` with **Ctrl+C**.

## The one switch (emailed code)

**Stop** and **Start** in the extension need a 6-digit code emailed to the signed-in account. They switch website recording **and** screen capture together. The server signs the new state; the extension sends that receipt with its heartbeat (`POST /extension-state`); `Switch/TrackingSwitch.cs` checks the signature with the public key built into it and saves the receipt in `%LocalAppData%\DigitalLifeAnalyzer\tracking-switch.json`, so a Stop survives a restart. A damaged file means stopped. When the server cannot be reached, tracking cannot be stopped or started.

- **A different server** has its own key pair: put its public key in `TrackingSwitch.ServerPublicKey` and rebuild. The private half stays in the server's `.env` (`TRACKING_SIGNING_KEY`) and nowhere else.
- **To change which account the agent listens to** (it keeps the first one it saw): with the old account, make sure tracking is on and sign out in the extension; end the agent in Task Manager; delete `tracking-switch.json`; start the agent; sign in with the new account.
- **Honest limits:** deleting `tracking-switch.json` while the agent is not running turns tracking on again, also without a code. A change reaches the agent only while a browser with the extension is running. Removing the extension leaves the last state as it was.

**The dashboard files.** The agent serves the built dashboard from the `ui` folder next to `Dla.Agent.exe` on its own local link (see "The dashboard files on the local link" below). The `ui` folder is not part of the repository and is not built by `dotnet build`: the dashboard is built in `cloud/frontend` and its `dist` folder is copied there (the publish script comes in a later step, and the dashboard's own change to read the token from the page is also a later step, so today the served page is only as good as the build you copy in).

**Not done yet** (do not assume any of these work): the publish script and the dashboard's use of the token meta tag, tracking of any kind, any transfer of events from the extension, watching for consent being withdrawn while the agent runs (a deleted consent file takes effect at the next start), an `.exe` package or installer (start-with-Windows is wired, see "Starting automatically", but only for a program file named `Dla.Agent.exe`).

## Starting automatically

After the user accepts once, nobody runs `dotnet run` or any other command again:

1. Windows signs the user in and starts `Dla.Agent.exe` from the ONE per-user entry `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\DigitalLifeAnalyzer` (it is also listed in Windows Settings > Apps > Startup, where it can be switched off).
2. The single-instance guard is taken first. A second copy exits silently.
3. Consent is checked. Valid consent: no window is shown. No consent: the consent window is shown, nothing else exists, and the start-up entry is removed.
4. After consent only: the tray icon, the local link (a new recording session id), SQLite (`%LocalAppData%\DigitalLifeAnalyzer\dla.db`, 30-day cleanup, import of the older JSONL) start, and the start-up entry is written (once; repeating it changes nothing).
5. The extension finds the agent on `127.0.0.1` by itself (it asks `/status` and sends events). The agent never starts a browser by itself: it asks Windows to open the default browser **only when you click "Open dashboard" in the tray menu**, and only for its own address `http://127.0.0.1:<port>/` (nothing else can be opened; tests never start a browser).

If the agent itself crashes or is ended, nothing restarts it until the next sign-in: there is deliberately no second watchdog mechanism.

## What the program collects

**Nothing by itself.** The Chrome/Edge extension is the ONLY activity collector. The program only receives the extension's finished browser periods on `127.0.0.1`, checks them, stamps the recording session id, optionally adds the title/artist the Windows media controls show for a browser tab that was playing, and saves them to SQLite. From those stored periods it calculates the reports on request; the reports hold page titles and site names (see "Reports and their two lists"), and stay on this PC. There is no desktop tracker: no foreground-application tracking, no program names, no Python process, and no idle or presence measurement. A Stop with an emailed code, or withdrawing consent, makes the status link tell the extension to stop recording.

## One icon

The agent is built so that a Windows user sees **exactly one** tray icon while it runs:

1. **One guard for the whole product.** The first thing `Main` does (`AgentStartup`, before any window, file, icon or listener) is take a named mutex, `Local\DigitalLifeAnalyzer.Agent.<your user SID>`. The name depends only on who is logged in and which Windows session: not on the data folder, the working directory, the build mode or any test setting. Two copies started by the same user, from anywhere, ask for the same name, so the second one gets "taken" and **exits silently**, having created no icon, no window, no listener and no file. Two different users, or two sessions, have different names and do not block each other.
2. **The guard cannot be lost.** It is held in a static field for the life of the process (so the garbage collector can never release it) and is freed when the program ends. Windows frees the name even if the process is killed.
3. **One icon per process.** The Windows icon is created only inside `Show()`, and only if no other tray in this process owns the process's single icon. A second request does nothing. `AgentHost` also never creates a second tray, and only after consent.
4. **The icon is removed on every way out:** Windows logoff or shutdown (`SessionEnding`), Ctrl+C under `dotnet run`, an unhandled exception, normal application exit and process exit. They all call the same idempotent `Stop`.
5. **One line in `agent.log`** (written only after consent) says `Agent started. Process id N. Single-instance guard acquired: yes.` so you can check later which process ran. A refused copy writes nothing.

**What no code can prevent:** a **force-ended agent** (Task Manager, a crash that skips cleanup, a killed debugger) always leaves a **ghost icon** in the tray until the mouse passes over it, because Windows only notices the icon is dead when it tries to use it. Testers should end a development run with **Ctrl+C** in its terminal. To clear ghosts, hover over them, or restart Explorer (Task Manager, Windows Explorer, Restart). The agent itself keeps its icon if Explorer restarts: the WinForms notification icon re-adds itself when Windows broadcasts that the taskbar was re-created (not confirmed on a real PC yet).

## Local status endpoint (status only)

After consent, `AgentHost` starts a tiny local web endpoint so the browser extension can ask one question: "may I record right now?". **The `/status` route itself is status only: it carries nothing about what you did.** (The same link also receives the extension's finished periods at `POST /events`, gives the reports to the dashboard and the extension, and serves the dashboard files. Those parts are described below; reports now hold page titles and site names.)

```
GET http://127.0.0.1:49721/status
-> {"consented":true,"trackingEnabled":true,"consentVersion":1}
```

- **Never before consent.** Nothing listens until the consent gate says yes (it is created by `AgentHost`, not at start-up). Ending the program closes the port.
- **This PC only.** It binds to `127.0.0.1` (a plain loopback socket), so other computers cannot reach it.
- **Fixed routes only** (`/status`, `POST /events`, the five report routes, and the dashboard files). Any other path or method, a wrong `Host` header, a malformed or repeated header, or an oversized request gets `403` (or a hang-up).
- **Origin allowlist.** Only a request whose `Origin` is exactly `chrome-extension://<id>` (Chrome and Edge) or `moz-extension://<uuid>` **and** whose ID is in the allowlist gets `200`. Web pages (`https://...`, `http://localhost`, `null`) and requests with no Origin get `403`. CORS headers (`Access-Control-Allow-Origin`) are sent **only** to an allowed origin, and only echo that origin.
- **Extensions that send no Origin.** Tested in Edge: a `GET` from an extension that has the host permission carries **no `Origin` header** (the browser treats it like a same-origin request). Such a request is answered with `200` only if it has **no Origin** and an `X-DLA-Extension-Id` header whose value is an allowlisted ID, and the answer has no CORS header. A request that has an Origin is judged by the Origin alone (a good ID header does not rescue a bad Origin). A web page cannot send a custom header without a CORS preflight, and the preflight (`OPTIONS`) gets `403`. Like the Origin, the ID header is self-declared, so it keeps web pages out but not a program on this PC.
- **`consented` is `false` while tracking is stopped** (with a code), and also without consent, so an extension that follows it stays silent. `trackingEnabled` is never `true` without consent. `consentVersion` is `0` without consent.
- **If the port is taken**, the agent logs one line and keeps running (tray works, extension sees "agent unreachable" and records nothing).
- The port is the constant `AgentLinkConfig.DefaultPort` (49721) in `Link/AgentLinkConfig.cs`, the one place for the port and the allowlist. The link sits behind the `IAgentLink` interface so it can be swapped for Native Messaging later.

### The allowlist file

The agent has a built-in list of allowed IDs (`AgentLinkConfig.BuiltInExtensionIds`): `facfnlbfamjpolgenifllpjedenekdlb`, the ID that the `key` in the extension's manifest gives. The Chrome Web Store ID will be added there later. More IDs can be added in `%LocalAppData%\DigitalLifeAnalyzer\agent-link.json`. **The file is optional** and the agent never creates it. Format:

```json
{ "allowedExtensionIds": [ "abcdefghijklmnopabcdefghijklmnop" ] }
```

(That ID is made up. Use your own.) A missing, corrupt or oversized file adds nothing (the built-in IDs still work); entries that do not look like a real ID are dropped. The file is read when the agent starts, so restart after editing it.

**Developer only:** an unpacked copy made from the repository's manifest already has the built-in ID. A copy with another ID (the `key` removed or changed) is found at `chrome://extensions` or `edge://extensions` (Developer mode on) and added to the file. Do not commit your `agent-link.json`.

### Reports and their two lists

`GET /reports/weekly/current`, `weekly/previous`, `monthly/current`, `monthly/previous` and `GET /dashboard/today` (today only; the UI token only, not the extension) are calculated from the stored events each time they are asked for (`Reports/ReportGenerator.cs`); nothing is stored. They need consent and tracking ON, else `403`. Besides the totals, every one of them has two lists, added after the older fields, so the older fields are unchanged:

- **`links`: the top items of each of the four platforms, by tab title.** Always four entries, in the order instagram, youtube, tiktok, facebook, even when empty (the platform cards stay). Each entry: `platform`, `items` (`title`, `activityType`, `seconds`, `visits`), `untitled` (`seconds`, `visits`) and `notListed` (`items`, `seconds`, `visits`).
- **`sites`: the other sites, by domain.** `sites` (`domain`, `seconds`, `quickVisit`), `notListed` (`sites`, `seconds`), `quickVisitSites` and `quickVisitSeconds`.

What they hold and how they are worked out:

- **Items.** The same platform, content kind (Reel, Short, video) and cleaned title is one item. `seconds` is the watching time in the report's period, taken from the same non-overlapping time as the rest of the report (a moment counts once, landing pages are not content, an event across midnight or a month end is cut there). `visits` is the **sum of `content_count`** of the events that **start** in the period, so it agrees with the report's content counts. **Top 10 per platform**; the rest are summed in `notListed`. Per platform, listed items + `untitled` + `notListed` = that platform's content seconds and counts.
- **Title cleaning.** Spaces are collapsed, a leading notification counter such as `(3) ` is removed (it changes between visits to the same video), a title that is only the platform's own name (a page that has not loaded its video yet) counts as untitled, and a title is cut to 120 characters (never in the middle of an emoji). Letter case is kept. A missing, blank, masked or generic title is **untitled**: its time and visits are in `untitled`, never shown as an item.
- **Facebook has no titles.** The extension keeps no title on Facebook, and this report never lists Facebook items: all of it is in `untitled`.
- **Sites exclude the four platforms.** `sites` is built only from time on pages whose platform is **not** instagram, youtube, tiktok or facebook, grouped by domain (lower case). So **listed sites + `notListed` = `otherPlatformsSeconds`** exactly (`notListed` also holds time on pages with no domain), and the four platform cards plus the sites add up to the total. **At most 100 sites** are listed, biggest first; the rest are summed in `notListed`.
- **Quick visit = strictly under 300 seconds** (5 minutes) of a site's **total time in the report's period** (a week's report judges the week, a month's the month, today's dashboard today; 300 exactly is not quick). `quickVisitSites` and `quickVisitSeconds` cover every site, also the ones cut off by the 100-site limit.
- **Size.** Estimated (not measured on real data): about 8 to 12 KB more per report in normal use, up to about 40 KB in the worst case, because the default JSON writer escapes non-ASCII titles.

**Privacy: reports are no longer only numbers.** They now hold **page titles** (video titles of the four platforms) and **site names** (domains). They never hold an event id, an address (URL), a session id or the text of a page. They go **only over the loopback link** (`127.0.0.1`) to the dashboard and the allowlisted extension, and are **never sent to the cloud**: nothing in the agent builds a cloud summary, and the summary format (`contracts/summary-format.md`) has no field for a title. Titles are only as private as the extension made them: it keeps no title for a masked address, on webmail and chat sites, or on Facebook.

### The dashboard files on the local link

The same link also gives out the dashboard's own files, and only these requests (`Dashboard/StaticFiles.cs`, called from `Link/LocalStatusLink.cs`):

- `GET /` and `GET /index.html` (both are `ui\index.html`) and `GET /assets/<name>` for files directly inside `ui\assets\`. Nothing else: no directory listing, no other folder, no fallback page. A file that is missing, too big (5 MB, or 256 KB for the page), locked or not allowed gets the usual `403`, never `404`, and never a crash.
- **Names:** 4 to 100 characters of `A-Z a-z 0-9 . _ -`, starting with a letter or digit, no `..`, no Windows device name (`CON`, `NUL`, `COM1`...), and one of these lower-case extensions: `js css png svg ico webp woff2`. The request text is never decoded (so `%2e%2e`, `%5c`, a backslash, a colon, a query, upper case and non-ASCII all simply do not match) and is never used to build a path: it is only a key into a fresh listing of `ui\` and `ui\assets\`. Symbolic links and junctions, hidden and system files are left out of that listing, and the found file's full path must still lie inside `ui\`.
- **Same checks as everything else, in this order:** the exact `Host` header (`127.0.0.1:<port>`), then the UI-token branch exactly as before (a request that carries `X-DLA-UI-Token` is decided there alone, so `GET /` with the token is still `403`), then the dashboard files, then the extension checks exactly as before. Only `GET`. A request with an `Origin` other than the agent's own (`http://127.0.0.1:<port>`) gets `403`; no `Origin` (what a browser sends for a same-origin `GET`) or the agent's own is accepted.
- **No CORS header is ever sent** with a dashboard file, and every file carries `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, `Cross-Origin-Resource-Policy: same-origin` and `Referrer-Policy: no-referrer`. The page also carries a content security policy that allows scripts, styles and images from the page's own address only (no inline script, no `data:`), `frame-ancestors 'none'` and `X-Frame-Options: DENY`.
- **The token in the page.** When it serves `index.html`, the agent puts `<meta name="dla-ui-token" content="TOKEN">` right after the opening `<head>` tag, with the CURRENT token (it changes at every agent start), so the page can send `X-DLA-UI-Token` on its own requests. The page is read again on every request, the token is never cached, logged or put in any other file. A page with no `<head>` is not served (one log line). If the agent has no usable token the page is served without the tag and its report calls are refused.
- **The `ui` folder** is `AppContext.BaseDirectory\ui`, worked out once in `Program.cs` and used by both the tray item and the link.

**Known limits (read these):**

- **Other Windows users on the same PC can fetch the page.** The link is bound to `127.0.0.1`, so other computers cannot reach it, but any other Windows user or program on this PC can open `http://127.0.0.1:49721/`, read the token in the page, and then ask for the reports. **Those reports now include the video titles and the list of sites you visited, not only aggregate numbers**, so another Windows user on the same PC could read what you watched and which sites you used. Before the dashboard files existed, the token lived only in `ui-access.token` in your own profile folder; now it is also reachable over the loopback port without any file access. It is accepted for now and is a limit of this design. Browser extensions that may read pages on `127.0.0.1` can read the tag too.
- **At most 8 connections at once** (the limit the link already had). A browser may keep spare connections open that send nothing; each holds a slot until it closes or the 3 second request timeout ends it, and a ninth connection is dropped. A test records this behaviour; it is not changed.
- **A running page does not follow an agent restart:** the token changes at every start, so a dashboard tab that stays open across a restart shows its reports as refused until the tab is reloaded.
- **Title lag after a tab switch.** The title is the browser's tab title, which can still show the previous video for a moment after you move to a new one. The extension drops an unchanged title when the video changes inside a tab, but after switching to another tab a short slice of time can be credited to the previous title. Not confirmed on a real browser yet.
- **The same title for different videos merges.** The stored address masks video ids, so the title is the only identity: two different videos with the same title are one item, and the same video watched twice is one item with two visits.
- **Private or unlisted video titles are shown.** Whatever title the tab shows is listed, including the title of a private or unlisted video, on the local dashboard (and to anyone who can read the dashboard, see the first limit). Webmail and chat sites keep no title (the extension drops them), but their domain is listed in `sites`, like any other site.
- **A visit can be 0 on an item that has time.** Visits count where an event starts: a video that began before the period (say the evening before Monday) has its first minutes in the previous week and shows time in this one with no visit here.
- The dashboard files are read from disk on every request, so a `ui` folder copied in later works without a restart.

### Security notes

- The Origin check keeps ordinary **web pages** out. It is not a defence against another program on this PC, which can send any Origin header it likes. The `/status` route exposes only status. The report routes are different: they hold video titles and site names, so they need the UI token (or an allowlisted extension), consent and tracking ON, and the "Known limits" above apply.
- **A token cannot be shared safely with an extension** (an extension has no secret store the agent can trust), so a token on the extension's routes would give false security. **A stronger design for event transfer from the extension was planned for Day 3 and is not built.** Today the extension's `POST /events` is protected only by the Host check and the allowlisted Origin or extension id, which a program on this PC can imitate.

## Where consent is saved

`%LocalAppData%\DigitalLifeAnalyzer\consent.json`, created **only after Accept**:

```json
{ "consentVersion": 1, "acceptedAtUtc": "2026-10-28T05:15:00Z" }
```

The file counts as consent only if it is well formed **and** its `consentVersion` equals the current terms version in `Consent/ConsentText.cs`. A missing, empty, corrupt, older or newer file means **not consented**, and the consent window is shown again. The same folder holds `agent.log`, with only the agent's own status lines, never anything you did.

Honest limit: the file is plain text on your PC, so someone with access to your account could edit it. It records your own local choice; it is not a security boundary.

When the meaning of the terms changes, raise `ConsentText.Version`. Everyone is then asked again.

## For developers only

End users never run terminal commands. They will install a normal `.exe` that starts with Windows (a later day). The commands below are only for developers.

You need the .NET 10 SDK. In a terminal, in this folder (`device/agent/`):

```
dotnet build Dla.Agent.sln
dotnet test Dla.Agent.sln
dotnet run --project Dla.Agent
```

- `dotnet test` runs the automatic tests. They use a throwaway folder, never your real `%LocalAppData%`. They never show the tray icon.
- `dotnet run --project Dla.Agent` opens the real consent window, and after Accept it **leaves a tray icon running until you press Ctrl+C** in that terminal. **Accepting writes your real consent file.** To try it without touching your real consent, point the program at a temporary folder first (PowerShell):

  ```
  $env:LOCALAPPDATA = "$env:TEMP\dla-try"; New-Item -ItemType Directory $env:LOCALAPPDATA -Force | Out-Null
  dotnet run --project Dla.Agent
  ```

  To start fresh, delete that folder (or just `consent.json`). End the agent with **Ctrl+C** in its terminal. Ending it from Task Manager can leave a ghost icon in the tray until you hover over it.
- Rebuilding fails while the agent is running (the `.exe` is locked). End it first (Ctrl+C under `dotnet run`, otherwise Task Manager). To run the tests while the agent is running, build somewhere else: `dotnet test Dla.Agent.sln --artifacts-path .test-build` (the folder holds only `bin` and `obj`, which git ignores; the tests look for `contracts/` above their folder, so keep it inside the repository).

## How the code is organized

| Piece | Role |
|---|---|
| `Program.cs` | Wires the pieces together. A no-console Windows program. First line of defence: `SingleInstance`. |
| `SingleInstance.cs`, `AgentStartup.cs` | The one guard (named mutex, held in a static field) and the "guard first" start-up step. |
| `ExitCleanup.cs` | Removes the tray icon on logoff, Ctrl+C, crash, application exit and process exit. |
| `AgentLauncher.cs` | The start-up in order: onboarding, then (only with consent) the tray, then run until the session ends. |
| `OnboardingFlow.cs` | Valid consent, else ask, then save on Accept only. |
| `Consent/*` | The terms text and version, the strict consent file reader and writer, and the gate. |
| `Ui/ConsentForm.cs` | The consent window. It only reports the decision; it saves nothing. |
| `AgentHost.cs` | Starts the tray and the status link only if the consent gate says yes (it checks again itself). |
| `Link/*` | The status endpoint: `LocalStatusLink` (loopback socket, request check), `AgentLinkConfig` (port and allowlist), `AgentStatus` (the JSON), `IAgentLink`. |
| `AgentApplicationContext.cs` | The tray-only lifecycle: no window, ends at sign-out, shutdown or Ctrl+C. It refuses to exist unless the host started. |
| `Tray/TrayController.cs`, `TrayIconFactory.cs` | The tray icon, its menu and the placeholder icon drawn in code. |
| `Dashboard/*` | `IDashboard` and `LocalDashboard` (can the dashboard be opened now: link up and `ui\index.html` there), `IBrowserLauncher` and `BrowserLauncher` (the one place that starts another program: it opens only `http://127.0.0.1:<port>/` in the default browser, and only after a click), `StaticFiles` and `StaticResponse` (gives out `ui\index.html` and `ui\assets\<name>` for exact `GET` targets only, never decodes the request text, uses it only as a key into a fresh listing, skips links, adds the token meta tag to the page; `LocalStatusLink` asks it after the UI-token branch and before the extension checks). |
| `AgentState.cs` | Whether tracking is on or stopped. Only `Switch/TrackingSwitch.cs` changes it. Not consent. |
| `Switch/TrackingSwitch.cs` | Checks the server's signed receipt, keeps the newest one, and switches tracking on or off. |
| `AgentLog.cs` | The small status log, written only after consent. |

## What comes later

1. Event transfer from the extension (design decided Day 3).
2. Packaging as a normal `.exe`.

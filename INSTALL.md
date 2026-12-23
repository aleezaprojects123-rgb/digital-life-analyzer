# Installing Digital Life Analyzer

Digital Life Analyzer has two parts, and you need both:

- a **Windows program** (the agent), which runs in the tray, stores your records and shows the dashboard;
- a **browser extension** for Chrome or Edge, which notices which website is active.

You need Windows 10 or 11 (64-bit) and Chrome or Edge.

**Read this first:** while tracking is on, the program takes a screenshot of the window you are using every few seconds and reads the text in it, to work out what kind of activity it is. The screenshot and the text stay in memory only; they are never saved or sent. This covers every program on the PC, including private browser windows. The consent window explains it in full.

## 1. Download

On the [Releases page](https://github.com/aleezaprojects123-rgb/digital-life-analyzer/releases), download both files:

- `DLA-Agent-<version>-win-x64.zip`
- `dla-extension-<version>.zip` (the extension has its own version number)

## 2. The Windows program

1. Right-click the agent zip, choose **Extract All**, and pick a folder you will keep.
2. Open that folder and double-click **Dla.Agent.exe**.
3. The program is **not signed**, so Windows may say "Windows protected your PC". Click **More info**, then **Run anyway**. Only do this for a file you downloaded from the Releases page above.
4. Read the consent window. If you agree, tick **I have read and agree** and click **Accept**. If you decline, nothing is recorded.

An icon appears in the tray (the notification area, near the clock; it may be under the **^** arrow). After you accept, the program also starts by itself when you sign in to Windows.

## 3. The browser extension

The extension is not in the Chrome Web Store yet, so you load it by hand. This is temporary.

1. Extract the extension zip into a folder you will **keep**. The browser reads the files from that folder every time, so do not delete or move it.
2. Open `chrome://extensions` (Chrome) or `edge://extensions` (Edge).
3. Turn **Developer mode** on.
4. Click **Load unpacked** and choose the folder that contains `manifest.json`.

Chrome may show a reminder about extensions in developer mode when it starts.

## 4. Create your account and sign in

An account is needed to stop or start tracking. Recording itself starts when you accept the consent window.

1. Click the extension's icon (under the puzzle-piece button if you do not see it), then **Sign in**.
2. The first time, click **Create account**, fill in your email and password, and create it. Check the email address carefully: the codes go there.
3. Then sign in with the same email and password.

Signing in and the codes need an internet connection.

## 5. Stop and start tracking

Click the extension's icon and press the button to stop or start. A **6-digit code** is emailed to you; type it in. If you do not see the email, check your **Spam** folder.

One switch controls both website recording and screenshots. The tray icon has no pause and no Quit. If the server cannot be reached, tracking cannot be stopped or started.

## 6. See your dashboard

Right-click the tray icon and choose **Open dashboard**. It opens in your browser and reads from the program on your PC.

## Where your data is

Your records are in `%LocalAppData%\DigitalLifeAnalyzer` (paste that into File Explorer's address bar). Records in the database are **deleted after 30 days**, while the program is running.

Two things are not covered by that:

- A second copy of your website records may be written to `agent\data\events.jsonl` inside the folder you started the program from. **It is not cleared automatically.**
- Your account (email address, hashed password, and whether tracking is on or off) is kept on the server. Your websites and screenshots are never sent there. There is no button to delete the account yet.

You can keep a program from being screenshotted by listing it in `excluded-apps.json` in the data folder, then restarting the program.

## Uninstall

1. In Windows, open **Settings > Apps > Startup** and turn **Digital Life Analyzer** (it may be listed as Dla.Agent) off.
2. Open **Task Manager**, find **Dla.Agent**, and click **End task**.
3. Remove the extension on `chrome://extensions` or `edge://extensions`.
4. Delete the folder you extracted the program into, and the extension folder.
5. To delete your records, delete `%LocalAppData%\DigitalLifeAnalyzer`.

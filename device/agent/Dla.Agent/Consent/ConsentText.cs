namespace Dla.Agent.Consent;

/// <summary>
/// The terms and privacy text the user must accept, and its version.
///
/// Bump <see cref="Version"/> whenever the meaning of the text changes. A saved acceptance of any other version
/// is treated as NOT consented, so the user is asked again.
///
/// Keep this text true. It must match CLAUDE.md and contracts/event-schema.md, and it must say honestly what is
/// read and what is stored.
/// </summary>
public static class ConsentText
{
    // 2: app names are now active (they were "not active yet" in version 1), media titles are described, and starting with Windows is disclosed.
    // Idle tracking and the desktop program tracker were removed afterwards and their sentences deleted. The version stayed 2 on purpose:
    // the text then promised LESS than before.
    // 3: screen capture is on: the window in front is screenshotted and read with OCR, and the category and program name are stored.
    //    It captures MORE than before, so everyone who accepted version 2 is asked again and nothing runs until they accept.
    // 4: website recording is stopped and started with an emailed code (which needs an account on the server, so the email address
    //    and password now leave this PC), and the times tracking was off are recorded. More is recorded and sent: asked again.
    // 5: the emailed code now stops and starts the screenshots too (one switch), and the tray has no pause and no Quit any more.
    //    The user's controls changed, so everyone is asked again.
    public const int Version = 5;

    public const string WindowTitle = "Digital Life Analyzer: privacy and consent";

    public const string Heading = "Before anything is recorded, please read this";

    public const string AgreeLabel = "I have read and agree";

    public const string Body =
@"Digital Life Analyzer is optional. Nothing is recorded until you accept below. Opening the app is not consent.

IMPORTANT: THIS APP TAKES SCREENSHOTS
While tracking is on, Digital Life Analyzer takes a screenshot of the window you are using, every few seconds, and reads the text in it (text recognition, also called OCR). It does this to work out what kind of activity you are doing.

SCREENSHOTS AND THE TEXT IN THEM
  • This covers every program on this PC, not only your web browser.
  • The screenshot and the text are processed in this PC's memory only. They are never saved and never sent anywhere.
  • Everything visible in that window is read, including messages, email, documents, anything you have typed that is on screen, and pop-ups that cover the window.
  • Private (incognito) browser windows are read too: a screenshot cannot tell them apart.
  • Only this is stored: the category (for example Education or Shopping), the name of the program (for example chrome), the start and end time, whether something was playing, and how sure the app is.
  • You can exclude programs, for example a password manager, by listing them in excluded-apps.json in %LocalAppData%\DigitalLifeAnalyzer and then restarting the app. An excluded program is never screenshotted, and only the start and end time are stored, without its name. No program is excluded until you add it.
  • No screenshots are taken while tracking is stopped or the PC is locked.

WEBSITES
  • Websites you visit in Chrome and Edge: the site's domain (for example youtube.com), a cleaned-up web address, how long you spend there, and the page title, except on sites where titles can be private (for example webmail).
  • The cleaned-up web address keeps only the scheme, domain and path. Everything after ""?"" or ""#"" is always removed, and parts that look like random ids or tokens are replaced with *.
  • These website records never include private (incognito) windows.
  • While something is playing in Chrome or Edge, the title, artist and album that Windows media controls show may be saved with the matching website visit.

STOPPING AND STARTING TRACKING NEEDS AN EMAILED CODE
  • After you accept, tracking is on: the browser extension records websites by itself and the app takes screenshots. Stopping tracking, and starting it again, each need a 6-digit code emailed to your account. You sign in to your account in the extension to get the code. Signing out needs a code too.
  • There is one switch for both. A Stop stops website recording and screenshots, and a Start starts both again. It stays as you left it after a restart.
  • When the Digital Life Analyzer server cannot be reached, tracking cannot be stopped or started.
  • There is one switch per account, so it applies to every PC and browser where you are signed in. The extension passes it to the app, so a change reaches a PC only while its Chrome or Edge is open with the extension. The app follows only the first account it sees.
  • The tray icon has no pause and no Quit. You can end the app without a code only in Task Manager or by uninstalling it. Signing out of Windows or shutting down also ends it, and it starts again the next time you sign in.

YOUR ACCOUNT (only if you sign in to the extension)
  • Your email address and password are sent to the Digital Life Analyzer server to sign you in.
  • The server keeps your email address, a scrambled (hashed) form of your password, a random number for this installation of the extension, whether tracking is on or stopped for your account and when that last changed, and your codes in scrambled form. No website, title, screenshot or activity goes with any of this.
  • The extension keeps your email address and a sign-in key on this PC, never your password. The extension and the app keep the server's signed on/off message, which holds a random account number.

TIMES TRACKING WAS OFF
  • The app records when tracking was off, from when to when, and why: stopped with a code, the app ending unexpectedly, or the extension not answering. To notice the last one, it checks whether Chrome or Edge has a window open.
  • These records are shown in your reports. They stay on this PC, are never sent anywhere, and are deleted after 30 days.

WHERE YOUR DATA STAYS
  • Your records stay on this PC. The database deletes them automatically after 30 days.
  • Your activity records are not sent anywhere unless you turn on sync (not available yet). Even then, only encrypted daily summaries leave this PC, never your individual records, web addresses, window titles, screenshots or the text read from them.
  • Honest limit: summaries are encrypted while they travel and while they are stored on the server, but this is not end-to-end encryption. The server can read the summaries.

WHAT IT NEVER DOES
  • It never saves a screenshot or the text read from it.
  • No keystroke logging: what you press on the keyboard is never recorded.

YOUR CONTROL
  • After you accept, Digital Life Analyzer can start by itself when you sign in to Windows and runs in the tray (the notification area). You can turn this off in Windows Settings > Apps > Startup. If you do not accept, or this consent is no longer on record, it does not start with Windows and nothing is recorded.
  • Tracking is optional. Stopping it needs a code and a working connection to the server. Ending the app in Task Manager or uninstalling it needs neither.
  • There is no delete button yet. To delete your records, end the app in Task Manager and delete the folder %LocalAppData%\DigitalLifeAnalyzer. A second copy of your website records may be in the file agent\data\events.jsonl, which is not cleared automatically; delete it too. This does not delete anything on the server.
  • If you decline or close this window, nothing is recorded and nothing is saved.";
}

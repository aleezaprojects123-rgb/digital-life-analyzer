# Digital Life Analyzer (DLA)

**Want to try it? See [INSTALL.md](INSTALL.md).**

Digital Life Analyzer is a screen-time app for Windows. It has two parts that run on the user's own PC: a browser extension for Chrome and Edge, and a Windows tray program (C# / .NET 10) with a local dashboard. Nothing is recorded until the user accepts the consent window.

- **Websites.** The extension and the program record which websites are used and for how long: the domain, a cleaned-up web address and the page title (left out on sites where it can be private, such as webmail). While something is playing, the title, artist and album shown by the Windows media controls may be saved too. No keystrokes and no page content are recorded, and the extension does not record private windows.
- **Screen reading.** While tracking is on, the program takes a picture of the window in front every few seconds and reads its text (OCR) to work out the kind of activity, using fixed rules. This covers every program, private browser windows included. The picture and the text are used in memory only and are never saved. What is stored is the category, the program name, the times, whether something was playing and how sure the program is.
- **Where the data is.** Website records, and everything else recorded about activity, stay on the PC.
- **The server.** Stopping or starting tracking needs a code emailed to an account. The server keeps account data only: the email address, a hashed password, an install ID, whether tracking is on or off, and what sign-in needs (hashed codes and sign-in keys, with dates). It receives no websites, titles, screenshots or activity.

**Planned, not built yet:** AI labels for website time (Study, Work, Entertainment, Social Media or Other), sending encrypted daily summaries to the cloud, and a web dashboard there with a distraction forecast, a nudge and a recovery plan.

## Folder layout

```
digital-life-analyzer/
  device/              Aleeza's side (runs on the user's PC)
    agent/             Windows tray program (C# / .NET 10): receives the extension's events, stores them in SQLite
    extension/         Chrome and Edge browser extension (Manifest V3): the only website collector (the agent also reads the screen in memory for text recognition)
  cloud/               Fatima's side (backend, database, dashboard)
  contracts/           Shared agreements between the two sides
  .env.example         Template of environment variable names (no real values)
  .gitignore           Files git must never commit
  README.md            This file
```

## Who owns what

| Folder | Owner |
|---|---|
| `device/` | Aleeza |
| `cloud/` | Fatima |
| `contracts/` | Shared: both must approve any change |

## Working rules

1. Aleeza and Fatima commit directly to main, only inside their own folder (device/ for Aleeza, cloud/ for Fatima), and run git pull before every push. Never force-push. Changes to contracts/ go through a pull request and need the other person's approval. Proposed by Aleeza on 27 Oct 2026; Fatima to confirm.
2. Only edit your own folder.
3. Changes in `contracts/` need approval from both of us.

## PUBLIC REPO RULES

**This repository is public. Anyone on the internet can read everything in it, including old commits.**

- **Never commit** passwords, API keys (Stripe, database), encryption keys, `.env` files, real activity data, or screenshots of real browsing.
- Use **test data only** in examples, tests and screenshots.
- Real secrets go in a local `.env` file (copy `.env.example`), which is ignored by git.
- If a secret is committed by mistake, tell the other person straight away. Deleting it in a later commit is not enough, because it stays in the history: the secret must be replaced (rotated) at its source.

## License

The license is still to be decided. Until a license file is added, no license is granted. Do not copy this code into other projects without asking the owners.

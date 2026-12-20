# Permission justifications (for store review)

Draft for the Chrome Web Store and Microsoft Edge Add-ons review. The extension asks for `tabs`, `storage`, `alarms`, the local agent address and the sign-in server address.

## `tabs`

**Used for:** reading the address (URL) and title of the active tab, and noticing when the active tab changes, so the user can see how their time is split between websites.

**How it is limited:**
- The URL is cleaned inside the extension before anything is kept: scheme, domain and path only; query string, fragment, port and any `user:password@` are removed; long random-looking or sensitive path segments are replaced with `*`.
- The title is shortened, and dropped for pages with masked paths and for webmail and messaging sites.
- Nothing is recorded unless the companion Windows app confirms the user has given consent and tracking has not been stopped. If the app cannot be reached, nothing is recorded.
- Internal browser pages, local files and private (incognito) windows are never recorded (`"incognito": "not_allowed"`).
- No content scripts: the extension never reads what is on a page, form fields or anything typed. It does not read captions, creators, audio, hashtags or any other content of what the user watches: it measures behaviour (which platform, what kind of activity, how long, how many items), not content.
- To count items (for example Reels watched) it compares the address of the page with the address it saw before. The item id in that address is held in memory only to notice a change; it is never stored or sent.

## `storage`

**Used for:** the Start/Stop lock's own state only: on or off and when it changed, a random id for this installation, the account's email address, a sign-in token that opens only the lock's routes, the server's signed on/off receipt, and whether a code is being waited for. Never a password, a code, a website or a title.

## `alarms`

**Used for:** one alarm every 30 seconds that sends the heartbeat below, so the Windows app can show when tracking was off.

## Host permission: `https://dla-backend-26v5.onrender.com/*`

**Used for:** creating an account, signing in, asking for and checking the emailed Start/Stop codes, and every 30 seconds asking whether the account's switch is on or off. Sends the email address and password (only to create an account or sign in), the installation id and the code. No website or activity data. This is the project's own server, reached only over HTTPS. The same address is in `backend-client.js`.

## Host permission: `http://127.0.0.1:49721/*`

**Used for:** one read-only request, `GET /status`, to the companion Windows app running on the same PC, to learn whether the user has consented and whether tracking is on, `POST /events` to hand it finished activity events, and `POST /extension-state` (which browser this is, and the server's signed on/off receipt).

**How it is limited:** the address is the user's own computer (loopback), so no data goes to any other server. The status request carries nothing about the user (only the extension's own ID in a header, so the app knows which extension is asking), and the answer is three fields: `consented`, `trackingEnabled`, `consentVersion`. The only other requests are the account, sign-in and code requests above.

## Not requested

`idle`, `scripting`, `activeTab`, `history`, `cookies`, `webRequest`, any website host permission, content scripts, optional permissions, externally connectable pages.

## Before submitting

- Remove the development `key` from `manifest.json` (see README) and use the store-assigned ID.
- Host the privacy policy page and link it in the listing (team decision 9).
- Re-check this file against the final manifest.

# Security

## Reporting a problem

Please use **Security > Report a vulnerability** on this repository instead of a public issue.

## How Calio protects your data

- **Google and Microsoft sign-in** use OAuth 2.0 in your own browser with PKCE and a state check. Calio never sees your password and never reads browser cookies.
- **iCloud and CalDAV** need a password, so use an app-specific one. Calio sends it only over HTTPS, and only to the server you entered, its subdomains or iCloud's own servers.
- **Permissions** are limited to your calendars and their events.
- **Storage:** sign-in tokens, app passwords, the Google key, iCal links, local events and the offline cache are encrypted with Windows DPAPI for your Windows account. `settings.json` holds preferences only and isn't encrypted.
- **Network:** calendar traffic is HTTPS only, and redirects to insecure addresses are refused. Calio contacts only the calendar services and iCal addresses you add. There is no telemetry.
- **Calendar content is untrusted:** malformed events are skipped, and the work one feed can cause is limited.
- **Windows:** Calio runs without administrator rights and loads the Windows libraries it calls from System32 only. It has no third-party dependencies.

## Limits to know about

- Encryption doesn't protect against other software already running under your Windows account.
- The exe isn't code-signed. Compare its SHA-256 with `SHA256SUMS.txt` on the release page, or build it yourself.
- **Open from the taskbar clock** is off by default. When on, it uses a mouse hook to notice clicks on the clock. It doesn't record or send anything.
- Google sign-in needs your own key. Never publish the JSON file you download from Google.

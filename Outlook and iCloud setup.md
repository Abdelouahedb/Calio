# Connect Outlook, iCloud and other calendars

Events you add in Calio are saved to the calendar you pick in the event form, so they appear on your phone and the web too.

## iCloud

You need two-factor authentication on your Apple Account.

1. Open https://account.apple.com, then **Sign-In and Security > App-Specific Passwords**, and create one named "Calio".
2. In Calio, open **Settings > Add account > iCloud**.
3. Enter your Apple Account email and the app-specific password, then select **Connect**.

Never enter your normal Apple password. You can cancel Calio's access at any time by removing the app-specific password on the same page.

## Nextcloud, Fastmail and other CalDAV services

1. If your provider offers app passwords, create one.
2. In Calio, open **Settings > Add account > Other (CalDAV)**.
3. Enter the CalDAV address from your provider's help pages, your user name and the password. For Nextcloud, the address is usually `https://your-server/remote.php/dav`.

The address must use https.

## Outlook.com and Microsoft 365

Microsoft requires every app to have an application ID. It isn't a secret, and one ID works for everyone who uses the same copy of Calio.

### Create the ID (once)

1. Open https://entra.microsoft.com and sign in. If Microsoft says you have no directory, create one by signing up for Azure. Microsoft may ask for a bank card.
2. Go to **Entra ID > App registrations > New registration** and name it "Calio".
3. Under **Supported account types**, choose **Any Entra ID Tenant + Personal Microsoft accounts**.
4. Under **Redirect URI**, choose **Public client/native (mobile & desktop)** and enter `http://localhost`.
5. Select **Register**, then copy the **Application (client) ID**. You don't need a client secret.

### Sign in

1. In Calio, open **Settings > Add account > Outlook or Microsoft 365**, paste the ID and select **Save ID**.
2. Select **Sign in with Microsoft** and finish in Edge.

A work or school account may need its administrator's approval.

## Good to know

- **Repeating events:** changes in Calio affect only the occurrence you chose.
- **Meetings:** when an Outlook meeting has guests, Outlook emails them about your changes. Meetings organized by someone else are read-only. On iCloud and CalDAV, all events with guests are read-only.
- **Moving events:** Calio can move an event between Google calendars, but not between Outlook, iCloud or CalDAV calendars.

## Problems

| Message | What to do |
| --- | --- |
| iCloud didn't accept that | Create a new app-specific password. They all stop working when you change your Apple password. |
| No calendars were found at that address | Check the CalDAV address in your provider's help pages. |
| Outlook sign-in was declined | Try again, or ask your workplace administrator to allow the app. |
| Microsoft shows an error about the redirect URI | Check that `http://localhost` was added as a mobile and desktop address, not a web one. |

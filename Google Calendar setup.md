# Connect Calio to Google Calendar

Two-way sync uses Google's official sign-in. Google requires every app to have a key, so you create a free one for yourself, once. It takes about five minutes. Calio never sees your password.

## 1. Create your key

1. In Edge, open https://console.cloud.google.com/auth/overview/personal and sign in with the Google account whose calendar you use. Only this account will be able to use the key.
2. Create a new project, or accept the suggested one.
3. For the application type, choose **Desktop app**.
4. Accept the terms and select **Continue**.
5. In the **OAuth client created** window, select **Download JSON**. Google shows the secret only this once, so keep the file until step 3 is done.

## 2. Turn on the Calendar API

1. Open https://console.cloud.google.com/apis/library/calendar-json.googleapis.com
2. Check that the project from step 1 is selected at the top.
3. Select **Enable**.

## 3. Sign in

1. In Calio, open **Settings > Add account > Google Calendar** and select **Import JSON**. Choose the file you downloaded. You can also paste the client ID and secret.
2. Select **Sign in with Google**. Edge opens.
3. Choose your account and allow both calendar permissions.
4. When Edge says "Calio is connected", close the tab. Your calendars appear within a few seconds.

You can now delete the JSON file. Calio keeps the key and sign-in encrypted for your Windows account.

## If Personal mode isn't offered, or doesn't allow Calendar

Use the standard setup:

1. Open https://console.cloud.google.com/auth/branding, select **Get started**, enter "Calio" and your email, and choose **External**.
2. Under **Audience**, select **Publish app**. If it stays in "Testing", Google signs you out every 7 days.
3. Under **Clients**, select **Create client**, choose **Desktop app**, and download the JSON.
4. Do steps 2 and 3 above. Google will warn that the app isn't verified, because it is your own private key. Select **Advanced**, then continue.

## Problems

| Message | What to do |
| --- | --- |
| Enable the Google Calendar API | Do step 2, wait a minute, then sync again. |
| Google rejected the client ID or secret | Download a new secret under **Clients** and import it again. |
| Calendar access wasn't granted | Sign in again and tick both permissions. |
| Google sign-in expired | Sign in again. If it happens weekly, publish the app as described above. |

## Without a Google key: iCal link (read-only)

1. In Edge, open Google Calendar **Settings** and select your calendar on the left.
2. Under **Integrate calendar**, copy **Secret address in iCal format**.
3. Paste it into Calio under **Settings > Add account > iCal link** and select **Add**.

Google can take several hours to update this feed. Treat the link like a password.

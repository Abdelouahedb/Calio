# Calio

A calendar flyout for Windows 11 with two-way sync for Google, Outlook, iCloud and CalDAV calendars. Native C# and WPF, one small exe, no ads and no telemetry.

<p>
<img src="screenshots/1-dark.png" width="270" alt="Calio in dark mode: clock, month and today's events">
<img src="screenshots/2-new-event.png" width="270" alt="Creating an event inside the flyout">
<img src="screenshots/5-light.png" width="270" alt="Calio in light mode">
</p>

- Live clock, month view and agenda above the taskbar
- Create, edit and delete events in Google Calendar, Outlook, iCloud, Nextcloud and other CalDAV calendars, with offline viewing
- Read-only iCal links, and a local calendar that needs no account
- Join buttons for Google Meet, Teams and Zoom
- Acrylic blur, light and dark modes, and your Windows accent color

## Install

1. Download `Calio.exe` from [Releases](https://github.com/Abdelouahedb/Calio/releases/latest).
2. Put `Calio.exe` in a folder where it can stay, such as `Documents\Calio`, and open it. Windows SmartScreen may warn you because the exe isn't code-signed: select **More info**, then **Run anyway**.
3. To keep its icon next to the clock, open **Settings > Taskbar icon** and choose **Next to the clock**.
4. In **Settings**, turn on **Start with Windows** if you want it. If you move the exe later, turn this off and on again.
5. Connect your calendar: see [Google Calendar setup](<Google Calendar setup.md>) or [Outlook, iCloud and others](<Outlook and iCloud setup.md>).

It needs Windows 11, which already includes everything else.

**Portable:** keep the empty `Calio-Data` folder next to the exe and everything is saved there. Without it, data is saved in `%LOCALAPPDATA%\Calio`. Sign-ins are encrypted for one Windows account, so on another PC you sign in again.

**Uninstall:** turn off **Start with Windows**, quit Calio from the tray, then delete the exe and its data folder.

## Use

| Action | How |
| --- | --- |
| Open or close | Tray icon, Win+Alt+C, or the taskbar clock (turn on in Settings) |
| Show, hide or restyle the icon | Settings > Taskbar icon: next to the clock, in the ^ menu, or off |
| Change month | Mouse wheel, arrows, or Page Up and Page Down |
| Jump to a month or year | Click the month name, then the year |
| Choose a day | Click, or arrow keys. Home returns to today |
| New event | +, N, or double-click a day |
| Change an event's date | Click Starts or Ends, then a day in the calendar |
| Save | Enter in the title, or Ctrl+Enter anywhere |
| Go back or close | Esc |

## Build

Run `build.ps1`, or `build.ps1 -Test` to run the tests too. It uses the compiler included with Windows, so there is nothing to install. The result is `bin\Calio.exe`. Run it with `--demo --pinned` to see sample data without touching your settings.

| File | Contents |
| --- | --- |
| `src/Flyout.xaml(.cs)` | Clock, calendar, agenda, details, editor |
| `src/SettingsView.xaml(.cs)` | Settings |
| `src/Styles.xaml`, `src/Theme.cs` | Control styles, colours, date formats |
| `src/Store.cs` | Calendars, events, sync, offline cache |
| `src/Providers.cs` | What every online account shares, and OAuth sign-in |
| `src/Google.cs` | Google Calendar API |
| `src/Outlook.cs` | Outlook through Microsoft Graph |
| `src/CalDav.cs`, `src/ICalText.cs` | iCloud and CalDAV, and safe editing of their events |
| `src/ICal.cs` | iCal reading and repeating events |
| `src/Native.cs` | Blur, positioning, shortcut, taskbar clock |
| `src/App.cs`, `src/TrayIcon.cs` | Startup, taskbar icon, reminders |

## Security

See [SECURITY.md](SECURITY.md) for how your data is protected and how to report a problem.

## License

[MIT](LICENSE). Calio isn't affiliated with Google, Microsoft or Apple.

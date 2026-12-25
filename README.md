<p align="center">
<a href="https://github.com/Abdelouahedb/Calio/releases/latest"><img src="screenshots/banner.png" alt="Calio, the calendar flyout Windows 11 is missing. Free, open source, no telemetry."></a>
</p>

<h1 align="center">Calio</h1>

<p align="center"><b>A free, open-source calendar for your Windows 11 taskbar.</b><br>
See your day in one click. Add an event and it lands in Google, Outlook or iCloud.</p>

<p align="center">
<a href="LICENSE"><img src="https://img.shields.io/badge/open_source-MIT-2ea44f" alt="Open source, MIT license"></a>
<a href="https://github.com/Abdelouahedb/Calio/releases/latest"><img src="https://img.shields.io/github/v/release/Abdelouahedb/Calio?label=release&color=8957e5" alt="Latest release"></a>
<img src="https://img.shields.io/badge/Windows-11-0078d4" alt="Windows 11">
<img src="https://img.shields.io/badge/telemetry-none-2ea44f" alt="No telemetry">
<img src="https://img.shields.io/badge/size-300_KB-f59e0b" alt="300 KB">
</p>

<p align="center">
<b><a href="https://github.com/Abdelouahedb/Calio/releases/latest">Download</a></b> &nbsp;·&nbsp;
<a href="#install">Install</a> &nbsp;·&nbsp;
<a href="#features">Features</a> &nbsp;·&nbsp;
<a href="https://github.com/Abdelouahedb/Calio/issues">Report a bug or idea</a>
</p>

## Why Calio

- **Free and open source.** Every line is here under the MIT license. Read it, change it, build it yourself. No paid version.
- **Private.** No telemetry, no ads and no Calio account. It talks only to the calendars you connect, and your sign-ins are encrypted on your PC.
- **Tiny and native.** One 300 KB exe in C# and WPF, with no installer and no third-party libraries. It isn't a web page in a window.
- **Two-way sync.** Create, edit and delete events without opening a browser.

## Screenshots

<p align="center">
<img src="screenshots/1-dark.png" width="270" alt="Calio in dark mode: clock, month and today's events">
<img src="screenshots/2-new-event.png" width="270" alt="Creating an event inside the flyout">
<img src="screenshots/7-search.png" width="270" alt="Searching events">
<img src="screenshots/8-import.png" width="270" alt="Importing a calendar file">
<img src="screenshots/5-light.png" width="270" alt="Calio in light mode">
<img src="screenshots/4-settings.png" width="270" alt="Settings: accounts, calendars and appearance">
</p>

## Features

- Live clock, month view and agenda above the taskbar
- Smooth scrolling through the weeks, in the style of the Windows 11 calendar
- Google Calendar, Outlook, iCloud, Nextcloud and other CalDAV calendars, with offline viewing
- Search by title, place or description, ignoring accents
- Import `.ics` files, such as a class or exam timetable, without duplicates
- Read-only iCal links, and a local calendar that needs no account
- Join buttons for Google Meet, Teams and Zoom
- Acrylic blur, light and dark modes, and your Windows accent color

## Install

1. Download `Calio.exe` from [Releases](https://github.com/Abdelouahedb/Calio/releases/latest).
2. Put `Calio.exe` in a folder where it can stay, such as `Documents\Calio`, and open it. Windows SmartScreen may warn you because the exe isn't code-signed: select **More info**, then **Run anyway**.
3. To keep its icon next to the clock, open **Settings > Taskbar icon** and choose **Next to the clock**.
4. In **Settings**, turn on **Start with Windows** if you want it. If you move the exe later, turn this off and on again.
5. Connect your calendar. Google and Outlook need a free key that you create once, and the guides walk you through it: see [Google Calendar setup](<Google Calendar setup.md>) or [Outlook, iCloud and others](<Outlook and iCloud setup.md>).

It needs Windows 11, which already includes everything else.

**Portable:** keep the empty `Calio-Data` folder next to the exe and everything is saved there. Without it, data is saved in `%LOCALAPPDATA%\Calio`. Sign-ins are encrypted for one Windows account, so on another PC you sign in again.

**Uninstall:** turn off **Start with Windows**, quit Calio from the tray, then delete the exe and its data folder.

## Use

| Action | How |
| --- | --- |
| Open or close | Tray icon, Win+Alt+C, or the taskbar clock (turn on in Settings) |
| Show, hide or restyle the icon | Settings > Taskbar icon: next to the clock, in the ^ menu, or off |
| Scroll through the weeks | Mouse wheel or touchpad |
| Change month | Arrows, or Page Up and Page Down |
| Jump to a month or year | Click the month name, then the year |
| Search events | The magnifying glass, or Ctrl+F |
| Import an `.ics` file | The arrow button next to + |
| Choose a day | Click, or arrow keys. Home returns to today |
| New event | +, N, or double-click a day |
| Change an event's date | Click Starts or Ends, then a day in the calendar |
| Save | Enter in the title, or Ctrl+Enter anywhere |
| Go back or close | Esc |

## Build

Run `build.ps1`, or `build.ps1 -Test` to run the tests too. It uses the compiler included with Windows, so there is nothing to install. The result is `bin\Calio.exe`. Run it with `--demo --pinned` to see sample data without touching your settings.

| File | Contents |
| --- | --- |
| `src/Flyout.xaml(.cs)` | Clock, calendar, agenda, search, file import, details, editor |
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

## Contributing

Calio is open source and everyone is welcome.

- **Like it?** Star the repository. It helps other people find Calio.
- **Found a bug or missing something?** [Open an issue](https://github.com/Abdelouahedb/Calio/issues).
- **Want to code?** Fork it, run `build.ps1 -Test` and open a pull request. There is nothing to install first.

Reports from people using Outlook, iCloud or several monitors help most, because those have had the least real-world testing.

## Security

See [SECURITY.md](SECURITY.md) for how your data is protected and how to report a problem.

## License

[MIT](LICENSE). Calio isn't affiliated with Google, Microsoft or Apple.

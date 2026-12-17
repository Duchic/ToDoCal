# ToDoCal for Windows

ToDoCal puts Google Calendar events and Todoist tasks on the same calendar. Plan your day in a desktop window or full screen, then use the Windows system tray for a quick look at what’s next.

**[Download ToDoCal.exe for Windows x64](https://github.com/Duchic/ToDoCal/releases/latest/download/ToDoCal.exe)** · [Release notes](https://github.com/Duchic/ToDoCal/releases)

Run the downloaded file to get started. It includes the .NET runtime and opens with demo data until you connect an account. To switch the interface to English, open the gear menu and choose **Vzhled → Jazyk → English**.

## Screenshots

### Three-day timeline and task planning

![ToDoCal in English showing a three-day timeline with Google Calendar events, Todoist tasks and the task planning panel](docs/screenshots/timeline.jpg)

### Monthly calendar

![ToDoCal in English showing a monthly calendar with events, Todoist tasks and a deadline flag](docs/screenshots/month.jpg)

### Daily overview in the system tray

![ToDoCal’s English system tray popup showing calendar events and Todoist tasks with priority checkboxes and project names](docs/screenshots/tray.jpg)

The screenshots use demo data.

## Features

| Feature | What you can do |
| --- | --- |
| **Calendar views** | See one day, three days or a week on the timeline, browse a month in a traditional grid, or scan the next 14 days in Agenda. |
| **Create and reschedule** | Add events and tasks from the toolbar or directly from the calendar. Drag items to change the date or time, preview the destination before dropping, and resize timed Todoist tasks from the bottom edge. |
| **Todoist planning** | Drag tasks from the planning panel’s undated, untimed and overdue lists onto the calendar. Sort or group the list, select several tasks at once, and move them to another date, project or section. |
| **Task details and shortcuts** | See priorities, labels, sections, subtasks and deadlines. Right-click a task to change its priority, deadline, project or section, or to move it to tomorrow, three days ahead, next Monday or a date you choose. Calendar events offer the same date shortcuts. |
| **Local work blocks** | Split a one-off Todoist task across several dates or time slots. Each block keeps its own start and duration in ToDoCal on this PC. |
| **Completion history** | Check off tasks directly in the calendar or tray. Completed tasks remain visible as muted cards when enabled, and you can click the checkmark to reopen a task. **Undo completion** restores the last task if its card is hidden. For a recurring task, you can undo the latest occurrence completed during the current app session while the next occurrence remains unchanged. |
| **Filters and search** | Choose which calendars and projects are visible, save your filter combinations, and search events and tasks by title, including open Todoist tasks without dates. |
| **Daily workload** | Set your working hours and see how much of each workday is booked. Overlapping items count once. You can also hide weekends in the weekly view. |
| **System tray** | Browse one day at a time near the Windows clock, see task priorities and projects, check off tasks and add new ones. The app keeps running in the tray when you close the main window. |
| **Appearance and language** | Switch between light, dark and black themes, choose an accent colour, and set separate font sizes for the timeline and month view. The interface supports English and Czech. |

## Connect your accounts

### Google Calendar

The GitHub release uses a Google OAuth client you configure in your own Google Cloud project. After you select its JSON file in ToDoCal, sign-in and consent take place in your web browser.

1. Choose or create a project in [Google Cloud Console](https://console.cloud.google.com/) and enable the [Google Calendar API](https://console.cloud.google.com/apis/library/calendar-json.googleapis.com).
2. Set up branding and the OAuth audience in **Google Auth Platform**. For an external app in testing, add the Google account you intend to use to the test users.
3. In [Clients](https://console.cloud.google.com/auth/clients), create an OAuth client of type **Desktop app** and download its JSON file.
4. In ToDoCal, open **Accounts**, choose **Choose JSON file**, select the file and approve calendar access in the browser. Enable **Allow editing** if you want to create, edit or move events in calendars where you have write access.

Google can require you to sign in again after seven days when your external OAuth app is in testing. [Google OAuth token expiry](https://developers.google.com/identity/protocols/oauth2#expiration)

### Todoist

1. In Todoist, open **Settings → Integrations → Developer** and copy your personal API token. [Todoist API documentation](https://developer.todoist.com/)
2. In ToDoCal, open **Accounts**, paste the token and choose **Connect Todoist**.

ToDoCal stores account credentials for the current Windows user in Windows Credential Manager. Calendar and active task data are held in memory while the app runs. Preferences, work blocks and local completion history are stored on this PC.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| `F11` | Toggle full screen |
| `Esc` | Leave full screen or close the active popup |
| `F5` | Refresh connected data |
| `Ctrl+K` | Search for an event or task |
| `Ctrl` + mouse wheel | Zoom the timeline |
| `Ctrl+Alt+T` | Open quick task entry from another app when the shortcut is available |

To quit the app, right-click its system tray icon and choose **Exit ToDoCal**.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows. Run `dotnet run` from the repository root, or build a self-contained executable with the following command.

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o dist
```

Distributors who manage their own Google OAuth app can pass `-p:GoogleOAuthClientFile="C:/path/to/client_secret.json"` to bundle their desktop client configuration and enable **Sign in with Google**. Before distributing such a build, check Google’s audience and verification requirements. [Google OAuth app verification](https://support.google.com/cloud/answer/13463073)

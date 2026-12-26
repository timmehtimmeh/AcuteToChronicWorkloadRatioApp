# Acute:Chronic Workload Ratio

An Avalonia desktop app that works out your **acute:chronic workload ratio (ACWR)** from your training, and helps you plan the next few days so it stays in the green zone. It pulls your workouts from Garmin Connect, including **TSS**. You enter a **perceived effort (RPE, 1–10)** for each session. The app then shows two ratios side by side, one from session RPE and one from TSS, on a month calendar and a 120-day chart.

![Main window](docs/screenshot.png)

![Plan ahead tab, dark theme](docs/screenshot-dark-plan.png)

![Power tab: power curve, FTP estimate and a ride compared](docs/screenshot-power.png)

![A heatmap export](docs/heatmap-example.png)

## Requirements

- The .NET 8 SDK, with Visual Studio 2022 (17.8 or newer), Rider or VS Code
- Windows, macOS or Linux. Windows builds target `net8.0-windows10.0.17763.0` (for toast notifications with buttons); macOS and Linux target `net8.0`. Visual Studio picks the right one automatically.
- Avalonia 11.3.x (it stays on the MIT-licensed 11.3 line), ReactiveUI for the view models

## Installing

Download the installer for your computer from the [Releases page](https://github.com/timmehtimmeh/AcuteToChronicWorkloadRatioApp/releases):

| | File | Notes |
|---|---|---|
| Windows 10/11 | `AcwrApp-win-Setup.exe` | Installs per user, no admin rights needed. Windows SmartScreen may warn because the installer isn't code-signed: *More info → Run anyway*. |
| macOS (Apple silicon) | `AcwrApp-osx-Setup.pkg` | Not signed or notarized, so macOS blocks it at first: right-click the installer (and the app, the first time) and choose *Open*, or allow it under *System Settings → Privacy & Security*. |
| Linux (x64) | `AcwrApp.AppImage` | `chmod +x AcwrApp.AppImage` and run it. |

An installed copy updates itself (see *Updates* below). A copy you build yourself doesn't.

## Building from source

1. Open `AcuteToChronicWorkloadRatioApp.sln`.
2. Set **AcwrApp** as the startup project and run it. NuGet restores Avalonia, ReactiveUI and Garmin's FIT SDK on the first build.
3. Optional: run the unit tests with Test Explorer or `dotnet test`.

From a terminal: `dotnet run --project src/AcwrApp`.

## Getting your workouts in

### Sync from Garmin Connect

**Sync Garmin** reads your activities through Garmin's official [Personal API](https://developer.garmin.com/gc-developer-program/personal/personal-api/). It's free and read-only, it only reaches your own data, and there's no approval step. SpinToRide connects the same way.

One-time setup:

1. Sign in to Garmin Connect on the **website** (connect.garmin.com), not the phone app.
2. Open **Settings → Personal API Key** (or press **Open Garmin's key page** on the *Garmin* tab of the app's **Settings…** window).
3. Press **Create Key**, accept the terms and pick how long it lasts.
4. **Copy the key right away**, because Garmin only shows it once.
5. In the app, open **Settings…**, paste the key on the *Garmin* tab and press **Save key**. The app checks the key with Garmin before saving it.

How syncing works:

- The first sync fetches the last 120 days. The ratio needs at least 28 days of history. To change that, use **Import from Garmin** in **Settings…** on the *Garmin* tab:
  - **How much:** *The last … days* (up to 7300, 20 years), *Between two dates*, or *Everything on Garmin*. **Import …now** fetches that period straight away. The first sync also starts at the beginning of the period and comes up to today. After that, syncs carry on from your newest activity.
  - **Leave out virtual rides** skips Zwift, MyWhoosh and other virtual rides.
  - **Only rides** skips runs, gym sessions and every other kind of activity.
  - The filters apply to every sync, automatic sync, Import now and the heatmap's year download. Files you import yourself aren't filtered.
  - Turning a filter on doesn't change what's already in the app. If there are matching activities from Garmin already here, the tab says how many and offers **Remove them**. They're removed like the trash can on a card, so a sync won't bring them back, and **Ctrl+Z** puts them back.
- Each later sync starts a week before the newest activity it has already seen. That way, changes made on Garmin after the fact (a TSS that appears once you set your FTP, say) still come through. **Fetch everything again on the next sync** re-reads the whole window.
- **Sync automatically** (on the *Garmin* tab of **Settings…**) syncs every hour, every 6 hours, every 12 hours or once a day, the same as pressing **Sync Garmin**. It's **once a day** unless you change it (or turn it off). It also runs while the app is only in the tray. If the computer was off or asleep when a sync was due, it catches up shortly after the app is running again. If Garmin can't be reached, it tries again 15 minutes later (sooner on the hourly setting), and the status bar says what happened.
- While it syncs, the **Sync Garmin** button shows a progress ring. While the app fetches the activity list, the ring fills by how much of the period it has covered. For *Everything on Garmin* there's no start date to measure against, so it spins instead. Then it fills again while GPS tracks and power data download (with a decimal under 10 %, since a few thousand activities can take a quarter of an hour), and shows a tick when everything's done. Hover over the button to see what it's doing. The *Garmin* tab of **Settings…** shows the same progress under **Import from Garmin**, with a count ("41 of 1,779").
- If Garmin has no file for an activity (one entered by hand, for example), the download skips it, doesn't ask for it again and carries on. If Garmin has trouble with one, that activity is tried again on the next sync. The download only stops for problems that affect every request: the key, the connection, five server errors in a row, or a rate limit that doesn't clear. Settings then says why it stopped, and **Sync Garmin** carries on from there.
- If Garmin says the app is making too many requests, the app waits and tries again: up to four times over about three and a half minutes, or as long as Garmin asks. The status line says how long it's waiting. Requests are spaced out a little so big imports are less likely to hit the limit.
- From each activity the app takes the start time, duration, distance, average HR, average power, NP, IF, **TSS**, Garmin's own training load, and the **perceived effort your watch asked for** after the workout, when there is one.
- Garmin only calculates TSS for activities with power data and an FTP set. For activities with power but no TSS (or a TSS of 0), the app estimates one from your FTP (see *FTP and estimated TSS* below). Activities without power have no TSS until you type one in, unless you turn on *TSS from heart rate*.
- The key is kept encrypted by your operating system and unlocked automatically when the app starts: on **Windows** in `garmin-api-key.dat` in the data folder, encrypted for your Windows account (DPAPI); on **macOS** in your login **Keychain** (*Workload Ratio* in Keychain Access); on **Linux** in your desktop **keyring** (GNOME Keyring, KDE Wallet or another Secret Service keyring; `secret-tool lookup application AcwrApp kind garmin-personal-api-key` shows it). Settings says where yours is. On a Linux desktop without a keyring it falls back to `garmin-api-key.dat`, readable only by you, and moves into the keyring if one turns up later, as does a key saved by an earlier version. Because the app isn't signed with an Apple developer ID, macOS may ask once after an update whether the app may use its Keychain item; choose *Always Allow*. You can also set the `GARMIN_PERSONAL_API_KEY` environment variable instead.

### Import files

**Import… → Workout files** (or drag files onto the window) accepts:

- **`.gpx` and `.tcx` files**, gzipped or not: GPS track, power and heart rate.
- **`.fit` activity files.** The app reads the session summary, including TSS and watch RPE when the file has them. Files named `<activityId>_ACTIVITY.fit`, as Garmin names them, get linked to the matching synced activity.
- **`.zip` files** from Garmin's *Export Original*.
- **Garmin Connect's activities CSV**: on connect.garmin.com go to *Activities → All Activities*, scroll until everything you want has loaded, then press **Export CSV**. The *Training Stress Score®* column comes in as TSS.
- **Your own CSV** with a `Date` column and any of `Minutes` / `Duration` / `Time`, `RPE`, `TSS`, `Title`, `Type`, `Notes`.

When an import overlaps something already in the app (same Garmin activity ID, or a start within 2 minutes and a similar duration), the existing workout is updated rather than duplicated. **An import or sync never overwrites your RPE, your TSS override or your notes.**

### Export a workout

Each workout's card in the day panel has **Export…** next to its other links (not on planned rides or rest days):

- **Original FIT file (from Garmin)**, for workouts synced from Garmin. The app doesn't keep original files, so it downloads the ride from Garmin again (your Garmin key is needed). This is the full recording, every second of GPS, power and heart rate, so you can upload it to Strava, TrainingPeaks and the like.
- **GPS track (GPX)**, when the app has the ride's track. It's the route only (a simplified path without times): good for maps and route planners, but sites that want a recorded activity need the FIT file.
- **Summary (CSV)**, for any workout: date, start, name, type, duration, distance, RPE (and where it came from), session RPE load, TSS (and where it came from), normalized and average power, intensity factor, average heart rate, power bests (5 s, 1, 5, 20 and 60 min), Garmin and Strava activity IDs, and notes.

The file name is suggested from the date and the workout's name, e.g. *2026-12-11 San Diego Road Cycling.fit*.

### Auto-import folders

The sections of **Settings → Your data** (auto-import folders, backups, backup files, the data folder) can each be collapsed; collapsed ones stay that way next time.

**Settings → Your data → Auto-import folders** lists folders whose new activity files come in by themselves. Use **Add a folder…**, or the **Add Zwift** / **Add Wahoo (Dropbox)** buttons that appear when the app finds those folders on your computer.

- **What it picks up:** `.fit`, `.gpx` and `.tcx` files (gzipped too), Garmin *Export Original* zips, and Strava exports (the zip, or an unzipped export folder), in subfolders as well.
- **Where they come from:** Zwift saves a FIT file of every ride in *Documents/Zwift/Activities*. The Wahoo app can save every ride to Dropbox: authorise Dropbox in the Wahoo app and turn on auto-sharing. With the Dropbox app installed, they then appear in *Dropbox/Apps/WahooFitness*.
- **When:** shortly after the app starts (catching up on files that arrived while it was closed), a few seconds after anything in a folder changes, and every 15 minutes in case a change went unnoticed (network and cloud folders don't always say). **Check now** looks straight away. A file still being written (changed in the last 20 seconds, or Zwift's *inProgressActivity.fit* during a ride) waits until it's finished.
- Files already read are remembered (`auto-import.json` in the data folder) and only read again if they change. **Remove** stops watching a folder; what it imported stays.
- **Matching:** a workout already here (synced from Garmin, say) only gets what it's missing from the file, such as a GPS track, power or TSS. Its name, type and duration stay. A workout you removed stays removed, and **Ctrl+Z** undoes an auto-import.
- Files named only by date and device (as Wahoo and Zwift name them) get the kind of activity as their name ("Road biking", "Virtual ride").
- Auto-imported files aren't filtered, so add Zwift's folder only if you want virtual rides. Strava exports found in a folder use your Garmin import filters.
- The folders are paths on this computer, so restoring a backup from another computer keeps this computer's list.

### Import from Strava

Strava can send you everything in your account: on strava.com go to *Settings → My Account → Download or Delete Your Account → Request your archive*, and Strava emails a link to a zip (it can take a few hours). Then use **Import… → Strava export (the zip Strava sends)**, or, if you've already unzipped it, **Strava export (already unzipped folder)**. Dropping the zip or the folder on the window works too, and so does picking the zip with **Workout files**.

- A sheet says what's in the export (how many activities, rides and virtual rides, over which dates) and what importing would do. **Only rides** and **Leave out virtual rides** start out the same as your Garmin import filters.
- Each activity takes its name, type and description (as notes) from the export's `activities.csv`. Its GPS track, power, heart rate and power curve come from its own `.fit`, `.gpx` or `.tcx` file (gzipped ones too).
- The **perceived exertion** you entered on Strava is used as the RPE (shown as *from Strava*), unless your watch recorded one or you've entered your own.
- **Activities already here** (synced from Garmin, say) are matched by start time and duration and only get what they're missing: a GPS track, power, the effort from Strava. Garmin's name, type, duration and TSS stay as they are. Importing the same export again adds nothing new, and **Ctrl+Z** undoes an import.
- Strava's activity times are in UTC. An activity with a FIT file gets its local time from the file. Without one, its start is placed using this computer's time zone, so a ride recorded while travelling may show at a different hour.
- An export in another language has an `activities.csv` the app can't read, so each activity file is read on its own instead, without the names and efforts.

## Using it

- **Calendar.** Each day shows its workouts (duration, name and RPE badge; a brown **?** means no RPE yet), the day's total TSS, and that day's ratios as two coloured pills (**RPE** and **TSS**). The last column holds weekly totals: hours, number of workouts, session RPE load and TSS. Click a day to open it in the right-hand panel.
- **Several workouts on a day.** Each one starts collapsed to a single line: name, duration, TSS and an RPE badge. The badge reads **RPE needed** (in orange) when there's no effort yet. Click a line to expand it.
- **Entering RPE.** In the day panel, click 1–10 on a workout. Hover a number to see its description, from *Very easy* to *Maximal*. If your watch recorded an effort, that's used until you pick your own. **Clear** removes your entry.
- **Short workouts as RPE 1.** In **Settings → Ratio → Short workouts**, tick *Count workouts under [10] minutes as RPE 1*, and change the minutes if you like. Warm-ups, a few minutes on the rollers and rides cut short then stop asking for an effort, and add their small load to the ratio. It covers the workouts already here, and new ones as they arrive; a line under it says how many it covers. Their cards show *1 – Very easy (short workout)*. An RPE you enter, your watch's or Strava's always comes first. Nothing is written into your own RPE, so changing the minutes or turning it off takes the 1s away again, and **Ctrl+Z** undoes the change.
- **Workouts without an RPE.** A workout with no RPE counts as zero session-RPE load. If many have none (gym sessions, swims, rides you didn't rate), the session-RPE chronic load stays low, and when you start entering RPE again the ratio jumps, which also makes *Suggest rides* hold back to keep it under 1.3. In **Settings → Ratio → Workouts without an RPE**, tick *Estimate missing RPE from TSS*: each workout with a TSS but no RPE then counts its TSS × your typical session-RPE load per TSS point (the median over your rated workouts; estimates don't feed back into it). Its card shows *Session RPE load: ≈…, estimated from its TSS* and still asks for an RPE; entering one replaces the estimate. An RPE from your watch, Strava or the short-workout rule comes first too. A line under the switch says how many workouts it covers, and **Ctrl+Z** undoes the change.
- **TSS override.** Type a TSS for a session without one, or to replace Garmin's number. Leave the box empty to use Garmin's TSS.
- **+ Add workout** adds a session that isn't on Garmin (gym, yoga…) with a name, duration, RPE and optional TSS.
- The **trash can** at the bottom right of a workout card (its tooltip says *Remove ride*, *Remove run*, *Remove walk*, *Remove workout* or *Remove rest day*) leaves it out of the calendar and the ratio. A Garmin re-sync, a Strava export or an auto-import folder won't bring it back. **Ctrl+Z** puts it back, and so does importing its file yourself (**Import…** or dropping the file on the window): the workout returns with the RPE, notes and GPS track it had, and the status bar says *brought back*.
- **Load numbers.** Below the two ratio cards, a table shows the selected day's acute load, chronic load and ratio by **both** methods (EWMA and rolling averages), for session RPE and TSS. It also shows that day's own load. The method the calendar and chart are using is marked *in use*. All loads are per day. Click **use this** next to the other method to switch to it (the same as the **Method** box under the calendar; Ctrl+Z undoes it).
- **Chart.** Shows the last 120 days ending at the end of the month on screen, with the zone bands behind the lines. Hover to read the values and click to jump to a day. Days before a full chronic window of history are drawn faded.
- **Method.** Switch between EWMA and rolling averages, change the acute/chronic window lengths, and, for rolling averages, choose *Uncoupled*.

### Finding workouts with no RPE or TSS

A workout without an RPE (or without a TSS) counts as zero for that ratio, and the ratio card says how many there are in the chronic window. **Show them** under that note highlights those workouts: their days get an amber outline and a *No RPE* or *No TSS* tag on the calendar, their cards in the day panel are outlined and opened, and a bar above the calendar lists them. Click one in the bar to jump to its day and fill it in. Each drops off the list as you fill it in, and once the last one is done the highlighting stops by itself (the status bar says so). **Stop highlighting** clears it any time.

### One method, or both

**Settings → Ratio** chooses whether the app offers both methods (EWMA and rolling averages, side by side in the day panel, switched with the Method box under the calendar or **use this** in the day panel) or just one. With one method, the app always uses it and the switches are hidden. The same tab shows the equations both methods use, with the numbers your current acute and chronic days give.

### Arranging the window

The app opens maximized. Drag the borders between the calendar, the day panel and the ratio chart to give any of them more room; everything inside resizes to fit, and the sizes are remembered. Double-click a border to put it back.

**Settings** opens as a sheet over the app rather than a separate window. Close it with **Done**, **Esc**, or a click on the dimmed app behind it.

**Zoom and pan the ratio chart.**
- **Zoom:** the mouse wheel, or a pinch on a trackpad or touchscreen, zooms around the pointer. Zoom out far enough and you see your whole history.
- **Move along:** drag the chart, or scroll sideways (Shift+wheel).
- **Select a day:** a click without dragging still selects that day. If the calendar moves to another month, the chart keeps your zoom and slides along to show that month.
- **Reset zoom:** in the chart's top right corner, it goes back to the months around the calendar.

## Undo and redo

**Ctrl+Z** undoes and **Ctrl+Y** (or Ctrl+Shift+Z) redoes; on a Mac use ⌘Z and ⌘⇧Z. The status bar says what each one undid or redid. Undo covers everything you change: RPE, TSS overrides, notes, names and durations; adding, removing, planning, skipping or logging workouts; clearing planned rides; FTP; the ratio method and windows; the short-workout and heart-rate TSS settings; and Garmin syncs and file imports. It goes back up to 100 steps.

- Quick repeated edits to the same thing (typing in a box, clicking a spinner) count as one step.
- While you're typing in a text box, Ctrl+Z first undoes the typing in that box, as usual.
- Undo never brings back a reminder notification that has already gone out.
- The history lasts until you quit the app.

## Planning ahead

Open the **Plan ahead** tab in the right-hand panel.

### Suggest rides

Both sections of the tab (*Suggest rides* and *Go / no-go*) start collapsed; click a heading to open it.

Pick where to start (today or tomorrow), how many days (1–14), what ratio to aim for (1.0 holds fitness steady; up to about 1.2 builds it; 1.3, the top of the green zone, rides right up to the limit) and, optionally, how many **rest days** you want, then press **Suggest**. For each day you get a ride or a rest day, its target TSS, RPE and duration, a short description, and the projected session-RPE and TSS ratios if you follow the plan.

- The planner keeps **both** ratios in the green zone (0.8–1.3) and aims for your target. It also follows a few training rules: no more than two hard days (RPE 7+) in a row, at most three hard days in any week, and at least one day off a week. These carry over from what you actually did in the past week.
- It picks from recovery spins, endurance, long endurance, tempo, threshold and VO2 intervals, track sessions and hard group rides, each in a few lengths. A ride's TSS comes from its length and intensity factor, so it doesn't depend on your FTP.
- **Rest days:** leave the box empty (*auto*) and the planner decides, with at least one day off a week. Enter a number and the plan has exactly that many rest days, placed on the days that keep the ratios greenest. Rest days you've already planned count towards the number. If the number can't fit, or the rest days push a day out of the green, a note says so and names the days.
- Days you've already planned (by hand or from an earlier suggestion) are kept as they are, and the rest of the plan works around them.
- **Add** puts one day on the calendar; **Add all to calendar** adds them all.
- When one ratio holds the plan back (it reaches your target or 1.3 while the other stays well under the target), a note says which, and why when it can tell: workouts with no RPE that count as zero session-RPE load, or workouts with no TSS.

### Go / no-go

Thinking about a particular ride? Pick the day and enter an expected TSS, or an RPE and a duration, or both, then press **Check**.

Before you enter anything, the panel shows what the chosen day has room for: the most TSS, and the most session-RPE load (RPE × minutes, with examples such as *1:30 at RPE 6*), that keeps **both** ratios at or under 1.3, and how much it takes to get above 0.8 when that's more than nothing. Like the limits after a check, each counts the other metric through your history: a TSS comes with the session-RPE load a ride that size usually brings for you. It also says whether a rest day keeps you green. Type only a duration and it gives the highest RPE for it; type only an RPE and it gives the longest ride. It updates when you pick another day, sync, or change the ratio method. If nothing more fits, it says to rest; if no amount gets both ratios into the green, it says so and gives the limits that keep them at or under 1.3.

- **GO**: every ratio stays in the green zone.
- **GO (on the easy side)**: nothing goes above 1.3, but a ratio stays under 0.8. It's safe, just lighter than you're used to, and the app says roughly how much would bring you into the green.
- **NO GO**: a ratio would go above 1.3. The app says which one and why, then gives the most you can do that day **in the terms you entered** (a TSS, or minutes at your RPE) that keeps *both* ratios at or under 1.3, and suggests the biggest ride that keeps you green, with **Plan this instead** to put it on the calendar. If even an easy spin is too much, it suggests a rest day.
- If you enter only TSS (or only RPE and duration), the other number is estimated from your own history (your typical session-RPE load per TSS point), and marked as estimated. That estimate can be what decides it: a ride under your TSS limit can still be a no-go because of the session-RPE load a ride that size usually brings, and the limit the app gives already accounts for that.
- The result stays up to date: switching between EWMA and rolling averages, changing the windows, or a sync re-runs the check for the same ride.
- Rides already planned for the days before count towards the check; a planned ride on the same day is replaced by the one you're checking.

### Planned rides on the calendar

- Planned rides appear in the calendar in *italics* with a thin outline and a "Plan:" prefix. Once a workout is recorded that day they get a ✓; days that pass with nothing recorded get a ✗.
- **Planned rides never count towards your ratio.** Future days with planned rides show *projected* ratios as outlined pills (e.g. *RPE ≈1.08*). The chart draws the projection as dashed lines.
- On a future day, **+ Plan a ride** adds a planned ride you can rename and set the duration, RPE and TSS for. The ratio cards for a future day show the projected ratio (≈) if your planned rides happen.
- **Rides to reconsider.** Every upcoming planned ride is checked against the projection, which assumes all your planned rides happen. If a ride would take a ratio above 1.3 on its day, it gets a red outline and a **!** in the calendar, and **⚠ Too much** on its card. The card explains which ratio goes too high, the most you can do that day, and a ride that keeps you green, with a **Swap for …** button (Ctrl+Z undoes it). This updates as you change the ride's duration, RPE or TSS, or add other plans around it.
- **Clear planned rides** (top of the *Plan ahead* tab) removes every planned ride and rest day from today on that hasn't happened yet, after you confirm. Past plans (with their ✓/✗) and recorded workouts stay. To remove a single planned ride, use the trash can on it in the day panel.
- **Export to a calendar app…** (under the planned-days count in the *Plan ahead* tab) saves planned workouts as a calendar file (`.ics`): the upcoming ones, the upcoming ones with rest days, or every plan including past ones. Each becomes an event at its planned time and length, titled like *Endurance (1:30)*, with the targets (duration, RPE, ≈TSS) and notes in its description; rest days become all-day events marked free. Skipped and removed plans are left out. To add them, import the file in Google Calendar (*Settings → Import & export*), or open it with Apple Calendar or Outlook. Each event keeps the same ID, so exporting again later updates the events in Apple Calendar and Outlook instead of adding copies (a plan you've since removed stays in the calendar app until you delete it there). A single planned workout has **Add to calendar app…** on its card.

## Reminders and notifications

On the day of a planned ride, at your reminder time (7 pm unless you change it), if nothing has been recorded the app sends a system notification asking whether you did it. If there's still nothing the next morning, it sends one more at 9:00. Rest days don't get reminders.

- **I did it** syncs with Garmin to find the workout. If your watch hasn't synced yet, it checks again every 10 minutes, up to 4 times. After that it offers **Log it from the plan**, which records the ride using the planned duration, RPE and TSS. Without a Garmin key, *I did it* logs it from the plan straight away.
- **Skip** marks the plan as skipped, and you get no more reminders for it.
- The same buttons appear in a yellow bar under the toolbar for anything planned today or yesterday that's still waiting, and on the planned ride in the day panel.
- **Windows:** toast notifications with *I did it* and *Skip* buttons. Pressing a button works even if the app was closed.
- **Linux:** desktop notifications with the same buttons (GNOME, KDE and others). The buttons work while the app is running.
- **macOS:** a Notification Center banner without buttons, because an unsigned app can't add them; use the bar in the app window.

Reminders only go out while the app is running. By default, closing the window keeps the app running in the tray (menu bar on macOS); quit it from the tray icon's menu. Hovering over the tray icon shows today's ratios, e.g. *Today: RPE 1.09 (green) · TSS 1.33 (high)*, using the method selected in the app. They update as soon as anything changes, and roll over to the new day at midnight. In **Settings… → Reminders** you can turn reminders off, change the time, stop the app from running in the tray, and have it start when you sign in (in the tray, without opening the window). Starting the app while it's already running brings the existing window back. On Linux, the tray icon needs a desktop with AppIndicator support (Ubuntu has it).

## Light and dark

The app follows your system's light or dark setting and switches as soon as you change it.

## Updates

An installed copy checks the GitHub Releases page 10 seconds after it starts and then every 12 hours. **Settings… → Updates**, or *Check for updates* in the status bar, checks straight away.

- **Automatically (the default).** A new version downloads quietly (Settings → Updates shows the progress). Then a blue bar says it's ready, with **Restart now** and **What's new**. If you don't restart, it installs when you quit, or as soon as the window is closed to the tray: the app saves, restarts into the tray on the new version, and reminders carry on. If the app is already in the tray (started at sign-in, say), it installs right after downloading. It waits for a running sync or import to finish first. If a download fails, the bar offers **Download** instead and the next check tries again.
- **Asking first.** Untick *Download and install updates automatically* in Settings → Updates. A bar then asks whether to **Download** a new version; once it's downloaded, choose **Restart now** or **Install when I quit**.

After a restart to install, the window comes back the way it was: open in the same place and size (or maximized on the same screen) if it was open, or in the tray if it was there. This takes effect from the version after 1.3.2, since it's the version being updated from that notes where the window was.

This takes effect from the version that has it: a copy of 1.1.0 or earlier still asks before its next update.

Updates are read from this repository's public releases, so **the repository has to be public** for updates to work.

### Publishing a release

Releases are built by GitHub Actions (`.github/workflows/release.yml`) with [Velopack](https://velopack.io). The workflow runs **only** when you ask for a release, never on ordinary pushes:

- push a version tag: `git tag v1.1.0 && git push origin v1.1.0`, or
- on GitHub, go to *Actions → Release → Run workflow* and enter the version (e.g. `1.1.0`).

The workflow runs the tests, then builds the Windows and Linux packages on Linux and the macOS package on a Mac, and publishes them all as release `v1.1.0` with notes generated from the commits. If the macOS build fails (or GitHub has no Mac runner free), the release still goes out for Windows and Linux. To add the macOS package later, run *Actions → Release → Run workflow* again with the same version and **Platforms** set to *macos*: it builds the Mac package from that release's tag and adds it to the release, leaving the Windows and Linux files as they are. The version number in `AcwrApp.csproj` is only used for local builds; releases take theirs from the tag.

## Power curve and FTP estimate

The **Power** tab in the right-hand panel shows your power curve: the best average power you've held for every duration from 1 second to 4 hours, over the last 42 days, 90 days, 365 days or all time. It's often called a critical power curve.

- **Estimated FTP** is 95% of your best 20-minute power, the usual field-test rule. Without a 20-minute effort, it uses critical power instead, then your best hour.
- **Smooth curve.** The main line is a power–duration model fitted to your bests: the omni-domain power–duration model (OmPD). It covers sprints to multi-hour rides with four numbers: sprint power, critical power (CP), W′ (the work you can do above CP) and how much power fades past 30 minutes. Your actual bests are drawn as small dots, and the tab says how closely the curve matches them.
  - A best-of curve mixes all-out efforts with durations you never really pushed. So the fit leans towards your hardest efforts: points above the line count four times as much as points below it. Gaps are measured in percent, so sprints and long rides count equally.
  - The fit needs a short effort (15 s or less), something between 2 and 20 minutes, and at least five durations. Without them, the raw best line is shown instead.
  - Your current FTP is a dashed green line. Hovering shows your best, the curve and the selected ride at any duration.
- **Use … W as my FTP** copies the estimate into the FTP box (Ctrl+Z undoes it), and every TSS estimate updates.
- **Comparing a ride:** select a day in the calendar and the Power tab draws that day's ride (orange) over your best curve. The table shows 5 s, 1 min, 5 min, 20 min and 1 h: your best with its date, this ride, and the ride as a percentage of your best. Hover the chart to read any duration; the best's date in the hover box is a link: click it to go to that ride (the calendar jumps to its day and the curve shows it). A ride with power also has **Show on power curve** on its card in the day panel, which opens the tab on that ride.
- **Where the data comes from:** the curve needs second-by-second power. FIT files you import include it. Garmin's activity list only has summaries, so after each sync the app downloads, in the background, the original file of each new activity with power (from the last year) or GPS (any date). It does this once per activity, keeps only the power curve and the GPS track, and discards the file. Rides synced before this feature show up as *N synced rides with power don't have their detailed power data yet* with a **Download** button.

## Ride maps and heatmaps

Everything happens in the one window. The **Calendar | Rides | Heatmap** switch in the toolbar changes what fills it (Ctrl+1 / Ctrl+2 / Ctrl+3). Switching back to Calendar leaves everything where it was.

**Rides** is a street map of all your rides with GPS tracks: the last 365 days, or pick the last 90 days or all rides. The map is light or dark to match your system's theme; pick **Street map**, **Light** or **Dark** in the top right to change it (remembered), or **Match system (default)** to go back.
- **Click a line** to see which ride it is: its date, time, length, TSS and RPE, with **Show this ride** and **Go to** its day in the calendar.
- **Overlapping rides:** where several pass close together, each is drawn in its own colour and listed with a matching dot. If more than six pass there, the six closest are coloured and the rest are listed below them with a plain ring.
- **Show map** on a ride's card in the day panel opens the same map with that ride in focus, in blue. Your other rides stay faint behind it; untick **Show my other rides** to hide them.
- **The focused ride's card:**
  - **‹ Earlier ride** and **Later ride ›** step through your rides.
  - **Show all rides** goes back to the whole map.
  - **Go to** goes to the ride's day in the calendar.
- **The ride's day** stays open in the side panel, so you can set its RPE or notes while you look.
- **Moving around:** drag to move, and scroll or use − / + to zoom. **Fit** shows the ride in focus, or where you ride most. The map can be the standard street map, a light grey one or a dark one.

![The Rides map: a click where several rides pass colours each one and lists them](docs/screenshot-map.png)

**Heatmap** in the toolbar shows a heatmap of everywhere you've ridden, where the calendar and chart were, with its options in the side panel. **Export…** saves it as a PNG. Roads you've ridden more often glow hotter. Each ride counts once per spot, so 80 laps of the velodrome count as one visit, not 80. The pull-downs (defaults in bold):

| Option | Choices |
|---|---|
| Which rides | Last 30 days, last 90 days, **last 365 days**, this year, a year you choose (type it in), last 50 rides, last 200 rides, all rides |
| Activities | **Rides only**, or every activity with GPS (runs, hikes…); **Include virtual rides** (off to start with) adds Zwift, MyWhoosh and other virtual rides, whose tracks are of the game's map |
| Map area | **Where I ride most** (the busiest area, ignoring one-off trips more than 40 km away), fit every ride, the same area you were last looking at on the Rides map, or **as shown in the preview** (picked for you when you pan or zoom it) |
| Background | **Dark map**, light map, street map, plain black, or transparent (for putting over something else) |
| Heat colours | **Fire**, Ice, Sunset, Neon green, Viridis, White, Ink (dark lines for light maps) |
| Image size | **1920 × 1080**, 3840 × 2160 (4K), 2048 × 2048 (square), 1290 × 2796 (phone wallpaper) |
| Text | Your own title (optional), drawn larger above the caption |
| Caption | **On**: number of rides, the date span and the distance, in **km** or miles (remembered) |
| Text colour | **Automatic** (white on dark maps, dark grey on light ones), white, black, the heat colour, or any colour from a picker |

The preview draws as soon as you open the heatmap and redraws whenever you change an option. **Drag it to move the map, and scroll (or double-click) to zoom**; the arrow keys and + / − work too once you've clicked it. The picture moves straight away and sharpens a moment after you stop, and Export saves exactly what's in the frame. Picking another map area puts the view back. While tracks are downloading from Garmin it refreshes every few seconds, so you can watch the map fill in. **Export…** saves it at full size. **Export all rides…** is a shortcut that uses every ride with GPS and fits the map to all of them, with the colours and size you've picked.

Notes:

- **Tracks** come from FIT files you import, or from Garmin: after a sync the app fetches the file of each new activity with GPS, keeps a simplified track (points every few metres where the road bends) and discards the file. Activities synced before this feature are counted in the heatmap's options, with a **Download tracks** button. Opening a ride's map fetches that ride's track straight away if it's missing.
- **A past year:** with **Select a year…**, **Download *year* from Garmin** fetches every activity from that year (and then their GPS tracks, in the background); the preview fills in as they arrive.
- **Older rides:** a heatmap of *all* rides only includes what's been synced. To go back further, pick a period under **Import from Garmin** in Settings (for example *Everything on Garmin*) and press **Import …now**, or use **Download <year> from Garmin** on the heatmap. The tracks for those older activities download in the background afterwards; a few thousand activities take a while, and you can keep using the app.
- **Maps** are © OpenStreetMap contributors and every map and export says so; keep that credit if you share a heatmap. Tiles are downloaded from openstreetmap.org (identifying the app, as its [tile usage policy](https://operations.osmfoundation.org/policies/tiles/) asks), at most two at a time, and kept for 30 days so each is fetched once. The dark and light styles are made from the same tiles on your computer, so there are no other map services or API keys. Plain black and transparent backgrounds need no download at all.

## FTP and estimated TSS

The **FTP** box at the top of the window holds your cycling FTP in watts.

- **From Garmin** reads it from Garmin Connect. It's also refreshed after every Garmin sync, unless you typed your FTP in yourself; a typed FTP is never replaced by a sync.
- Garmin doesn't document which of its services the Personal API includes. The app tries the places Garmin Connect keeps FTP (the latest-FTP biometric and your user settings). If none of them answers, type your FTP in.
- Hover the **i** next to the box to see where the FTP came from, how many workouts got an estimated TSS, and how many have no power data to estimate from.

Every workout that has power data but no TSS (or a TSS of 0) gets an estimate from the standard formula:

```
IF  = normalized power ÷ FTP
TSS = hours × IF² × 100        (1 hour at FTP = 100)
```

- If only average power is known, it's used in place of NP. That reads a little low for on-off efforts such as track sessions.
- For FIT imports whose session has no NP, the app works NP out from the power records: 1-second samples, 30-second rolling average, 4th-power mean, 4th root. Short dropouts are held; longer pauses are left out.
- Estimates show with a **≈** in the calendar and as *Estimated TSS: …, from NP … W at FTP … W* in the day panel. They count towards the TSS ratio.
- Estimates aren't saved. They're recalculated whenever the app starts, you import or sync, or you change your FTP, so changing FTP updates every estimate immediately. A TSS from Garmin, or one you typed in, is never replaced by an estimate.
- The app keeps a single FTP. Older rides are estimated with today's FTP, not the FTP you had at the time.

### TSS from heart rate

Workouts with heart rate but no power and no TSS from Garmin (runs, rides without a power meter, gym sessions with a strap) can get a TSS from heart rate too. Turn it on in **Settings → Ratio → TSS from heart rate** by entering your **lactate threshold heart rate** (LTHR): the heart rate you can hold for about an hour flat out, roughly your average over the last 20 minutes of a hard 30-minute solo effort. Many Garmin watches estimate it. Leave the box empty to turn it off. Like power TSS, an hour at threshold scores 100. Then pick how it's worked out:

- **From average heart rate**: `hours × (average HR ÷ LTHR)² × 100`. Works straight away for every workout. An average hides surges, so interval sessions come out low.
- **From time in heart-rate zones**: each stretch of the workout counts by its own `(HR ÷ LTHR)²`, added up second by second, so hard efforts weigh more than in an average. The day panel names the zones the workout mostly sat in (Joe Friel's cycling zones: Z1 below 81 % of LTHR, Z2 81–89 %, Z3 90–93 %, Z4 94–99 %, Z5a 100–102 %, Z5b 103–106 %, Z5c above that). It needs each workout's heart rate: imported FIT, GPX and TCX files already have it, and for Garmin workouts the files are downloaded in the background (once each), going back as far as **Settings → Garmin → Import from Garmin** starts (any date with *Everything on Garmin*). Until a workout's file has arrived, or if it has no heart-rate samples, it uses the average.

Power comes first: a workout with power is estimated from power, never heart rate, and one with power but no usable FTP gets no estimate until you set your FTP. A TSS from Garmin or one you typed in is never replaced. Heart-rate estimates show with a **≈** like power ones, and the day panel says which formula was used. Heart rate lags behind sprints and short intervals, so those are undercounted either way: session RPE still captures them. Ctrl+Z undoes changes to these settings.

## How the ratio is calculated

**Daily load.** Each day's load is the sum of its workouts' loads. Rest days count as zero.

- **Session RPE** (Foster): RPE × duration in minutes. A 90-minute session at RPE 7 is 630.
- **TSS**: your override, else Garmin's (or the file's) TSS, else the estimate from power and FTP.

A workout without a value for a metric (no RPE yet, or no TSS) adds zero to that metric. The day panel tells you how many such workouts fall in the chronic window, so you know when a ratio is understated.

**EWMA** (Williams et al., 2017), with λ = 2 / (N + 1), so 0.25 for 7 days and about 0.069 for 28 days:

```
acute_today   = load_today × λa + (1 − λa) × acute_yesterday
chronic_today = load_today × λc + (1 − λc) × chronic_yesterday
ratio         = acute / chronic
```

Both averages start at the mean daily load of your first 28 days rather than at zero. Starting at zero makes the chronic average lag for weeks and inflates every early ratio.

**Rolling averages**: the mean of the last 7 days ÷ the mean of the last 28 days ("coupled": the 28 days include the acute week). **Uncoupled** compares the last 7 days with days 8–28 instead.

**Zones** (Gabbett's commonly quoted bands):

| Ratio | Zone |
|---|---|
| below 0.8 | lighter than you're used to (blue) |
| 0.8 – 1.3 | the "sweet spot" (green) |
| 1.3 – 1.5 | ramping up fast (amber) |
| above 1.5 | load spike (red) |

Acute and chronic loads are shown per day, like ATL and CTL in TrainingPeaks. Ratios aren't shown for future days.

> ACWR is a useful way to watch how quickly load is ramping. Its use for predicting injury is debated in the research literature, and the zone limits are rules of thumb, not hard thresholds.

## Moving to another computer (export and restore)

**Settings → Your data → Export all my data…** saves everything in one `.acwrbackup` file: workouts with your RPE, notes and TSS overrides, planned rides, power curves, GPS tracks and settings. On the other computer, install the app and use **Restore from a backup…** there, or simply drop the file on the window or pick it with **Import…**. A sheet over the app then asks how to restore it:

- **Replace everything on this computer**: it ends up exactly like the backup, settings included. Use this when moving.
- **Add it to what's here**: workouts only in the backup are added, and its RPE, notes and TSS overrides fill in any that are missing here. Nothing here is overwritten and settings stay as they are.

**Backup files on your computer.** An installed copy of the app gives `.acwrbackup` files their own icon, and double-clicking one opens the app at the restore step. On Windows, each backup's icon also shows **how many rides it holds** (in the Medium, Large and Extra large icon views, and in Tiles). A small thumbnail handler draws it, which the app registers for your account only, with no admin rights needed. Backups made before this feature show the plain icon. On Linux, backups get the icon and open with the app, but no ride count: Ubuntu's Files app only runs thumbnail drawers installed system-wide. On macOS, backups don't get their own icon yet.

**A copy you build or unzip yourself** isn't installed, so it doesn't set this up by itself. Press **Set up** under **Settings → Your data → Backup files**. After that it keeps the registration up to date every time it starts, and **Remove** undoes it. This also works when you start the app with `dotnet AcwrApp.dll`. The ride count needs `AcwrThumbnails.dll` next to the app:
- Building on Windows (Visual Studio or `dotnet build`) makes it automatically if Visual Studio's **Desktop development with C++** workload is installed. Native AOT needs its linker. The first build takes about half a minute longer, and later builds only redo it when the handler's code changes.
- Without that workload, the build says it's skipping the handler and backups show the plain icon.
- Turn it off with `-p:BuildThumbnailHandler=false`.
- After the DLL appears, start the app once (or press **Set up again**). Then open a new Explorer window. Explorer caches thumbnails, so an old plain icon can linger until you clear the cache: Disk Cleanup → *Thumbnails*.

Either way, the current data is first saved to `backups/` in the data folder, and Ctrl+Z undoes the restore. The Garmin key isn't in backups (it's encrypted for one computer), so add it again in Settings on the new computer. Map tiles aren't included; they download again when needed.

## Where your data lives

| File | What |
|---|---|
| `workouts.json` | Every workout, with your RPE, TSS overrides and notes |
| `settings.json` | Method, windows, FTP, sync position, reminder and plan settings |
| `garmin-api-key.dat` | Your Garmin key, encrypted (Windows only; macOS and Linux keep it in the system keychain, see above) |
| `tracks/` | One simplified GPS track per activity (Google encoded polyline) |
| `map-tiles/` | Cached map tiles; safe to delete |
| `backups/` | Automatic copies of your data made before each restore |

The folder is `%LOCALAPPDATA%\WorkloadRatio` on Windows (earlier versions used `%LOCALAPPDATA%\AcwrApp`, which is also where the installer puts the app and which uninstalling deletes; data there is moved over automatically), `~/.local/share/AcwrApp` on Linux and `~/Library/Application Support/AcwrApp` on macOS. Set `ACWRAPP_DATA_DIR` to use another folder. Files are written atomically, and if `workouts.json` can't be read the app won't save over it.

## Project layout

| Piece | Where |
|---|---|
| Workout model, session RPE | `src/AcwrApp.Core/Workout.cs` |
| ACWR (EWMA, rolling, zones) | `src/AcwrApp.Core/AcwrCalculator.cs` |
| TSS estimate, normalized power | `src/AcwrApp.Core/TssEstimator.cs` |
| Power curve, fitted model (OmPD), FTP estimate, Garmin power download | `src/AcwrApp.Core/Power/` (`PowerCurve`, `PowerModel`, `FtpEstimator`, `ActivityDetailFetcher`) |
| GPS tracks, map maths, heatmap ride and area selection | `src/AcwrApp.Core/Maps/` (`Track`, `TrackStore`, `WebMercator`, `HeatmapSelection`) |
| Map tiles, heatmap drawing | `src/AcwrApp/Services/Maps/` (`TileCache`, `HeatmapRenderer`) |
| Heatmap and Rides map | `src/AcwrApp/Controls/TileMapControl.cs`, `src/AcwrApp/ViewModels/RidesMapViewModel.cs`, `src/AcwrApp.Core/Maps/RidePicker.cs`, `src/AcwrApp/Controls/HeatmapPreviewControl.cs`, `src/AcwrApp/Views/HeatmapOptionsPanel.axaml`, `src/AcwrApp/ViewModels/MainWindowViewModel.View.cs` |
| Power tab and chart | `src/AcwrApp/ViewModels/PowerViewModel.cs`, `src/AcwrApp/Controls/PowerCurveChart.cs` |
| Storage and merging | `src/AcwrApp.Core/WorkoutStore.cs` |
| Garmin Personal API | `src/AcwrApp.Core/Garmin/` (`GarminConnectService`, `GarminActivityParser`, `GarminFtpParser`, `GarminSync`) |
| FIT / CSV / GPX / TCX import, Strava export | `src/AcwrApp.Core/Import/` |
| Window, calendar, day panel | `src/AcwrApp/Views/MainWindow.axaml`, `src/AcwrApp/ViewModels/` |
| Ratio chart (with dashed projection) | `src/AcwrApp/Controls/AcwrChart.cs` |
| Planner, go / no-go, reminder rules | `src/AcwrApp.Core/Planning/` (`RidePlanner`, `RideCheck`, `RideCatalog`, `Baseline`, `ReminderRules`, `PlanRules`), `src/AcwrApp.Core/LoadProjector.cs` |
| Plan tab | `src/AcwrApp/ViewModels/PlanViewModel.cs` |
| Reminders and "I did it" | `src/AcwrApp/ViewModels/MainWindowViewModel.Reminders.cs` |
| Notifications | `src/AcwrApp/Services/Notifications/` (Windows toasts, Linux D-Bus, macOS banners) |
| Tray, single instance, start at sign-in | `src/AcwrApp/App.axaml.cs`, `src/AcwrApp/Services/SingleInstance.cs`, `src/AcwrApp/Services/AutoStart.cs` |
| Updates | `src/AcwrApp/Services/UpdateService.cs`, `src/AcwrApp/ViewModels/UpdateViewModel.cs`, `.github/workflows/release.yml` |
| Icon | `src/AcwrApp/Assets/`: `icon.svg` (48 px and up) and `icon-small.svg` (16–32 px) are the editable sources for `app.ico` and `logo.png` |
| Backup file type: icon, double-click to restore | `src/AcwrApp/Services/FileAssociation.cs`, `src/AcwrApp/Assets/backup-file.svg` |
| Explorer thumbnail handler (ride count on backup icons) | `src/AcwrApp.Thumbnails/`, a Native AOT DLL built on Windows by the release workflow (`dotnet publish src/AcwrApp.Thumbnails -c Release -r win-x64`), and by local Windows builds of the app when the C++ tools are there (the `BuildThumbnailHandler` target in `AcwrApp.csproj`) |
| Tests | `tests/AcwrApp.Core.Tests/` |

The Garmin Personal API is meant for personal use. Garmin states it isn't intended for commercial apps that serve many users.

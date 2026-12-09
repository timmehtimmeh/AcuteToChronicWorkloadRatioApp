# Acute:Chronic Workload Ratio

An Avalonia desktop app that works out your **acute:chronic workload ratio (ACWR)** from your training. It pulls your workouts from Garmin Connect, including **TSS**. You enter a **perceived effort (RPE, 1–10)** for each session. The app then shows two ratios side by side, one from session RPE and one from TSS, on a month calendar and a 120-day chart.

![Main window](docs/screenshot.png)

## Requirements

- The .NET 8 SDK, with Visual Studio 2022 (17.8 or newer), Rider or VS Code
- Windows, macOS or Linux (the project targets plain `net8.0`)
- Avalonia 11.3.x (it stays on the MIT-licensed 11.3 line), ReactiveUI for the view models

## Getting started

1. Open `AcuteToChronicWorkloadRatioApp.sln`.
2. Set **AcwrApp** as the startup project and run it. NuGet restores Avalonia, ReactiveUI and Garmin's FIT SDK on the first build.
3. Optional: run the unit tests with Test Explorer or `dotnet test`.

From a terminal: `dotnet run --project src/AcwrApp`.

## Getting your workouts in

### Sync from Garmin Connect

**Sync Garmin** reads your activities through Garmin's official [Personal API](https://developer.garmin.com/gc-developer-program/personal/personal-api/). It's free and read-only, it only reaches your own data, and there's no approval step. SpinToRide connects the same way.

One-time setup:

1. Sign in to Garmin Connect on the **website** (connect.garmin.com), not the phone app.
2. Open **Settings → Personal API Key** (or press **Open Garmin's key page** in the app's *Garmin settings…* window).
3. Press **Create Key**, accept the terms and pick how long it lasts.
4. **Copy the key right away**, because Garmin only shows it once.
5. In the app, open **Garmin settings…**, paste the key and press **Save key**. The app checks the key with Garmin before saving it.

How syncing works:

- The first sync fetches the last 120 days, which you can change in *Garmin settings…*. The ratio needs at least 28 days of history.
- Each later sync starts a week before the newest activity it has already seen. That way, changes made on Garmin after the fact (a TSS that appears once you set your FTP, say) still come through. **Fetch everything again on the next sync** re-reads the whole window.
- From each activity the app takes the start time, duration, distance, average HR, average power, NP, IF, **TSS**, Garmin's own training load, and the **perceived effort your watch asked for** after the workout, when there is one.
- Garmin only calculates TSS for activities with power data and an FTP set. For activities with power but no TSS (or a TSS of 0), the app estimates one from your FTP (see *FTP and estimated TSS* below). Activities without power have no TSS until you type one in.
- The key is stored in the app's data folder (`garmin-api-key.dat`). On Windows it's encrypted for your account (DPAPI); on other systems the file is readable only by you. You can also set the `GARMIN_PERSONAL_API_KEY` environment variable instead.

### Import files

**Import files…** (or drag files onto the window) accepts:

- **`.fit` activity files.** The app reads the session summary, including TSS and watch RPE when the file has them. Files named `<activityId>_ACTIVITY.fit`, as Garmin names them, get linked to the matching synced activity.
- **`.zip` files** from Garmin's *Export Original*.
- **Garmin Connect's activities CSV**: on connect.garmin.com go to *Activities → All Activities*, scroll until everything you want has loaded, then press **Export CSV**. The *Training Stress Score®* column comes in as TSS.
- **Your own CSV** with a `Date` column and any of `Minutes` / `Duration` / `Time`, `RPE`, `TSS`, `Title`, `Type`, `Notes`.

When an import overlaps something already in the app (same Garmin activity ID, or a start within 2 minutes and a similar duration), the existing workout is updated rather than duplicated. **An import or sync never overwrites your RPE, your TSS override or your notes.**

## Using it

- **Calendar.** Each day shows its workouts (duration, name and RPE badge; a brown **?** means no RPE yet), the day's total TSS, and that day's ratios as two coloured pills (**RPE** and **TSS**). The last column holds weekly totals: hours, number of workouts, session RPE load and TSS. Click a day to open it in the right-hand panel.
- **Entering RPE.** In the day panel, click 1–10 on a workout. Hover a number to see its description, from *Very easy* to *Maximal*. If your watch recorded an effort, that's used until you pick your own. **Clear** removes your entry.
- **TSS override.** Type a TSS for a session without one, or to replace Garmin's number. Leave the box empty to use Garmin's TSS.
- **+ Add workout** adds a session that isn't on Garmin (gym, yoga…) with a name, duration, RPE and optional TSS.
- **Remove** leaves a workout out of the calendar and the ratio. A Garmin re-sync won't bring it back.
- **Load numbers.** Below the two ratio cards, a table shows the selected day's acute load, chronic load and ratio by **both** methods (EWMA and rolling averages), for session RPE and TSS. It also shows that day's own load. The method the calendar and chart are using is marked *in use*. All loads are per day.
- **Chart.** Shows the last 120 days ending at the end of the month on screen, with the zone bands behind the lines. Hover to read the values and click to jump to a day. Days before a full chronic window of history are drawn faded.
- **Method.** Switch between EWMA and rolling averages, change the acute/chronic window lengths, and, for rolling averages, choose *Uncoupled*.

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

## Where your data lives

| File | What |
|---|---|
| `workouts.json` | Every workout, with your RPE, TSS overrides and notes |
| `settings.json` | Method, windows, FTP, sync position |
| `garmin-api-key.dat` | Your Garmin key (see above) |

The folder is `%LOCALAPPDATA%\AcwrApp` on Windows, `~/.local/share/AcwrApp` on Linux and `~/Library/Application Support/AcwrApp` on macOS. Set `ACWRAPP_DATA_DIR` to use another folder. Files are written atomically, and if `workouts.json` can't be read the app won't save over it.

## Project layout

| Piece | Where |
|---|---|
| Workout model, session RPE | `src/AcwrApp.Core/Workout.cs` |
| ACWR (EWMA, rolling, zones) | `src/AcwrApp.Core/AcwrCalculator.cs` |
| TSS estimate, normalized power | `src/AcwrApp.Core/TssEstimator.cs` |
| Storage and merging | `src/AcwrApp.Core/WorkoutStore.cs` |
| Garmin Personal API | `src/AcwrApp.Core/Garmin/` (`GarminConnectService`, `GarminActivityParser`, `GarminFtpParser`, `GarminSync`) |
| FIT / CSV import | `src/AcwrApp.Core/Import/` |
| Window, calendar, day panel | `src/AcwrApp/Views/MainWindow.axaml`, `src/AcwrApp/ViewModels/` |
| Ratio chart | `src/AcwrApp/Controls/AcwrChart.cs` |
| Icon | `src/AcwrApp/Assets/`: `icon.svg` (48 px and up) and `icon-small.svg` (16–32 px) are the editable sources for `app.ico` and `logo.png` |
| Tests | `tests/AcwrApp.Core.Tests/` |

The Garmin Personal API is meant for personal use. Garmin states it isn't intended for commercial apps that serve many users.

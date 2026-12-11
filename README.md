# Lifeline

Lifeline is a connection-blip detection and recovery plugin for [VibeSkua 2.0+](https://github.com/NinjaXz/VibeSkua).

When your connection drops, VibeSkua's auto-relogin can keep retrying while the network is still dead. That retry loop often breaks the Flash control and leaves the client stuck on a **"Clean Flash" / "Reinstall Flash"** popup. Lifeline watches for the blip first, holds VibeSkua back, and only restarts the client when it is genuinely unrecoverable — bringing it back with the same account and the same script.

- **Author:** Excite
- **Requires:** Windows 10/11 and VibeSkua 2.0.0 or newer

---

## What Lifeline Does

During a connection blip, Lifeline:

1. Detects consecutive failed pings and suppresses VibeSkua's auto-relogin while the link is down.
2. Waits for the network to be stable again, then allows a short grace period.
3. Checks the client's health — login state, map, player, and script activity.
4. Resumes the script in-process if the client survived but the script stopped.
5. Hands off to `LifelineHelper.exe` if the client is dead. The helper waits for the old client to exit, waits for the network, and relaunches it with its original arguments.
6. Catches the Flash popup while the blip window is active and restarts the client immediately.
7. Signals the host to switch to Grid View after a restarted client logs in.

Rate limiting prevents restart loops, and an optional guard leaves clients alone when they were intentionally launched with `--exit-on-script-stop`.

---

## Requirements

- **Windows 10 or 11.**
- **VibeSkua 2.0.0 or newer** (Avalonia client).
- The **.NET 10 Desktop Runtime**. VibeSkua 2.0+ already ships with what it needs; this is only a concern on unusual or portable setups.
- A working Flash installation. Lifeline can recover a client, but it cannot repair a genuinely broken Flash runtime.

> Lifeline is built and tested with the normal VibeSkua installation path. Custom or portable VibeSkua layouts are not officially supported.

---

## Install

### Option 1: Install from a release (recommended)

1. Close VibeSkua. If the Lifeline Helper is running, right-click its tray icon and choose **Exit**.
2. Download the latest `Lifeline-v<version>.zip` from the [Releases page](https://github.com/idragknight/Lifeline/releases/latest).
3. Open your VibeSkua plugins folder:

   ```text
   %APPDATA%\VibeSkua\plugins
   ```

4. Extract the contents of the zip **directly into that folder**, replacing any existing Lifeline files. The result must look like this:

   ```text
   %APPDATA%\VibeSkua\plugins\
   ├── Lifeline.dll
   ├── version.json              (update manifest, optional for manual installs)
   └── Lifeline\
       ├── LifelineHelper.exe
       ├── LifelineHelper.dll
       ├── LifelineHelper.deps.json
       └── LifelineHelper.runtimeconfig.json
   ```

5. Start VibeSkua. Lifeline appears under **Plugins → View Plugins**.

> **Important:** keep all four files in the `Lifeline` subfolder. The helper is a framework-dependent .NET application and will not start if only the `.exe` is copied.

### Option 2: Build from source

You need the **.NET 10 SDK** and **Git**.

```powershell
git clone https://github.com/idragknight/Lifeline.git
cd Lifeline
.\build.ps1
```

Close VibeSkua before running the script. `build.ps1` fetches the pinned Skua interface assemblies, builds both the plugin and the helper, and copies them into `%APPDATA%\VibeSkua\plugins`.

To compile without installing anything, use:

```powershell
.\build.ps1 -NoInstall
```

The plugin and helper are released together. Do not mix a `Lifeline.dll` from one version with helper files from another.

---

## Updating

### In-app updater

On Lifeline **1.2.0 or newer**:

1. Open **Lifeline Settings → About**.
2. Click **Check for Updates**.
3. If a newer release is available, click **Install Update** (or **Quick Update**).

Lifeline downloads the release, verifies its files, closes VibeSkua and its clients, replaces the plugin and helper, and relaunches everything.

Starting with **1.2.2**, this runs in the Lifeline update window, which shows the full plan — **Download → Verify → Close clients → Replace files → Relaunch** — plus live output and a progress bar. The window follows your active VibeSkua theme, so it matches the rest of the client. A successful update closes the window automatically after 8 seconds. A failure keeps the window open with **View Log** so you can see what went wrong.

> **One-time note:** if you are updating from **1.2.0 or 1.2.1 to 1.2.2**, the updater you already have installed performs this one update with its older progress dialog. The new update window is used from 1.2.2 onward.

### Manual update

Use this if you are on **1.1.1 or older**, if you use a custom VibeSkua layout, or if an in-app update fails.

1. Close VibeSkua. Right-click the Lifeline Helper tray icon and choose **Exit**.
2. Download the latest release zip.
3. Extract it over `%APPDATA%\VibeSkua\plugins`, replacing `Lifeline.dll` and the `Lifeline\` folder.
4. Start VibeSkua again.

> **1.1.1 and older:** do not use the in-app updater. Those versions expect the old `Lifeline.zip` asset name and cannot reliably relaunch clients after VibeSkua closes. Install the new release manually using the steps above.

Your Lifeline settings are managed by VibeSkua and are kept when the plugin files are replaced.

---

## Configuration

Open Lifeline settings from **Plugins → View Plugins → Lifeline**, or right-click the Lifeline Helper tray icon and choose **Open Plugin Settings**.

When **Enable Lifeline** is off, dependent settings are dimmed and cannot be edited, but their values are preserved and a banner explains why. The master switch, About tab, update checks, **View Log**, **Reset Defaults**, and **Close** stay usable. Non-destructive diagnostics remain available; the destructive **Test Restart** and **Test Flash Modal** actions are disabled.

### General

| Setting | Default | What it does |
|---|---|---|
| **Enable Lifeline** | On | Master switch. When off, no detection or recovery runs. |
| **Restart on Health Check Failure** | On | Lets the helper restart the client when it fails the post-blip health check. |
| **Restart on 'Reinstall Flash' Popup** | On | Restarts immediately when the Flash error popup is detected during a blip. |
| **Restart script if stopped** | On | Starts the script in-process when the client survived but the script stopped. |
| **Suppress VibeSkua auto-relogin** | On | Temporarily disables VibeSkua's own auto-relogin during a blip to prevent races. |
| **Enter Grid View after restart** | On | Asks the host to switch to Grid View after a restarted client logs in. |
| **Respect `--exit-on-script-stop`** | On | Does not restart clients that were intentionally launched to close when their script finishes. |

### Network

| Setting | Default | What it does |
|---|---|---|
| **Ping target** | `8.8.8.8` | Host used for connectivity checks. A hostname or IP works. |
| **Failure threshold** | `2` | Consecutive failed pings required to declare a blip. |
| **Ping timeout (ms)** | `2000` | Time allowed for each ping attempt. |

### Recovery

| Setting | Default | What it does |
|---|---|---|
| **Restore stability window (s)** | `10` | How long the connection must stay up before recovery begins. |
| **Grace after restore (s)** | `10` | Extra wait before checking client health. |
| **Activity window (s)** | `30` | How long to watch for stat changes to confirm the script is active. |
| **Max restarts per hour** | `5` | Per-account restart limit. Protects against restart loops. |

### Test & Diagnostics

The settings window includes built-in checks:

- **Test Ping** — pings the configured target. Works even while Lifeline is disabled.
- **Test Grid** — asks the host to toggle Grid View.
- **Helper Status** — checks whether `LifelineHelper.exe` is running and starts it if needed.
- **Test Restart** — writes a restart request and exits the client so the helper can relaunch it. Disabled while Lifeline is off.
- **Test Flash Modal** — simulates a Flash crash and exercises the same restart path. Disabled while Lifeline is off.

---

## Logs and Data

Use **View Log** in Lifeline settings for a live view of both logs.

| What | Where |
|---|---|
| Plugin log | `%APPDATA%\VibeSkua\plugins\Lifeline\lifeline.log` |
| Rotated plugin log | `%APPDATA%\VibeSkua\plugins\Lifeline\lifeline.log.old` |
| Helper log | `%APPDATA%\VibeSkua\lifeline\helper.log` |
| Runtime state | `%APPDATA%\VibeSkua\lifeline\` (requests, client registry, relaunch plan, helper version) |

The plugin log rotates at roughly 2 MB. Logs and runtime state are safe to delete **while VibeSkua and the helper are closed**; deleting them while a client is running can interrupt recovery. Do not delete `Lifeline.dll` or the helper files unless you are reinstalling.

Logs can contain account names and script paths. Redact anything personal before posting them publicly.

---

## Troubleshooting

### Lifeline does not appear in the plugin list

- Confirm VibeSkua is **2.0.0 or newer**.
- Confirm `Lifeline.dll` is directly in `%APPDATA%\VibeSkua\plugins`.
- Confirm the `Lifeline` subfolder contains all four helper files.
- Restart VibeSkua and check `lifeline.log`.

### The helper is not running

- Open **Lifeline Settings → Test & Diagnostics → Helper Status** and click **Check / Start**.
- Check the tray for the Lifeline icon. If it is missing, start `LifelineHelper.exe` from `%APPDATA%\VibeSkua\plugins\Lifeline`.
- Review `%APPDATA%\VibeSkua\lifeline\helper.log` for startup errors.

### The client is not restarting after a blip

- Make sure **Enable Lifeline** and **Restart on Health Check Failure** are both on.
- Verify the ping target is reachable and the failure threshold is not set too high.
- Check whether the client was launched with `--exit-on-script-stop` while **Respect `--exit-on-script-stop`** is on.
- Confirm the account has not hit **Max restarts per hour**.
- Run **Test Restart** from Test & Diagnostics to exercise the helper path.

### The Flash popup keeps coming back

Lifeline can catch the popup during a blip, but it cannot repair a broken Flash installation. If the popup returns even when Lifeline is working, reinstall the Flash runtime used by VibeSkua.

### An update failed

- Leave the update window open if it is still visible and click **View Log**.
- Check `%APPDATA%\VibeSkua\lifeline\helper.log` for the failing step.
- Close VibeSkua and the helper, then install the latest release manually.
- On 1.1.1 or older, always update manually.

### Multiple clients

The helper tracks the clients VibeSkua has launched and relaunches the ones that were still alive when the update or recovery request was processed. If a client was already closed manually, it is left alone.

---

## Feedback

- **Bugs and installation problems:** [open an Issue](https://github.com/idragknight/Lifeline/issues). Include your Lifeline version, VibeSkua version, what you expected, what happened, and the relevant log lines (redacted).
- **Questions, ideas, and general discussion:** use [GitHub Discussions](https://github.com/idragknight/Lifeline/discussions).

---

## License and Disclaimer

Lifeline is released under the [MIT License](LICENSE).

This is an independent community plugin. It is not affiliated with Artix Entertainment or NinjaXz/VibeSkua. Use automation software at your own risk; the author is not responsible for account bans, suspensions, or other consequences. Lifeline is provided "as is", without warranty of any kind.

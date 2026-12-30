# K750 Solar tray applet

A small system-tray applet for the **Logitech K750 solar keyboard**. It shows
the keyboard's battery level and the current light level (lux) in the tray,
colour-codes both, warns when the battery is low, estimates time-to-empty when
draining, and tells you whether the light is bright enough to charge.

The K750 has no official battery readout on current operating systems. This
applet talks to the keyboard directly through its Logitech Unifying receiver
(HID++ feature `SOLAR_DASHBOARD`, `0x4301`) to read battery % and light level.

Two independent versions are provided — pick the one for your OS:

| Platform | Files | Language |
|----------|-------|----------|
| Windows | `K750Battery.cs`, `build.bat`, `install.bat`, `uninstall.bat` | C# (compiled with the built-in .NET `csc`) |
| Linux / SteamOS | `k750_solar_tray.py` | Python 3 |

Both do the same thing and share the same protocol handling, thresholds, and
tray layout.

## Get it

Clone or download from GitHub:

```bash
git clone https://github.com/Elderun-cod/k750-solar.git
```

Or grab a release from the
[releases page](https://github.com/Elderun-cod/k750-solar/releases).

## What the tray shows

Two tray icons, both always shown (the light icon can be hidden from the menu):

- **Battery icon** (marked with a small **battery** symbol) — the battery
  percentage. Its colour is a gradient from **dark green (full)** through yellow
  to **red (empty)**, so level reads at a glance (~60 %+ green, ~50 % yellow,
  ~25 % red/orange).
- **Light icon** (marked with a small **sun** symbol) — the current light level
  in lux (abbreviated for large values, e.g. `1k`). Its colour is the
  **charge state**:
  - **Red** — too dim, the battery is **draining** (the battery tooltip/menu
    then shows a rough time-left estimate).
  - **Yellow** — enough light to **hold the battery idle**.
  - **Green** — enough light to **charge**, and it's charging.

Right-click (Windows) or click (Linux) either icon for the menu:

- **Battery:** current charge, e.g. `Battery: 30%`
- **Light:** current light level, e.g. `Light: 58 lux`
- **Charge verdict:** `Enough light – charging` / `Holding – light keeps it
  idle` / `Too dim – draining`
- **Battery: ~Xh Ym left** — shown only while draining (a rough estimate; see
  below)
- **Check light now** — asks the keyboard for a fresh reading immediately
- **Save diagnostics report** — writes a scrubbed report (app state + recent raw
  reports, no personal data, no tokens) to the Desktop to attach to an issue
- **Get update… / Check for updates** — checks GitHub for a newer version
- **Start with Windows** / **Start at login** — toggle auto-start
- **Show light icon** — show/hide the second (light) icon
- **Keep icons visible (Windows settings)…** — opens Windows' Taskbar settings
  (see below)
- **Quit**

### Keeping the icons visible (Windows)

Windows decides whether a tray icon sits on the taskbar or hides in the overflow
(`^`) flyout — there is no supported way for an app to force "always show", it's
a per-user Taskbar setting. Use the **Keep icons visible** menu item to open the
right settings page, then switch **K750Solar** to "always show". Because the app
installs to a fixed Program Files path, that choice sticks across updates.
(On Linux/SteamOS the tray icon is always shown.)

A low-battery notification fires once per drain at **15 %** and re-arms once the
charge climbs back above **25 %**.

### Thresholds (tunable near the top of each source file)

| Constant | Default | Meaning |
|----------|---------|---------|
| `CHARGE_LUX` | 100 | at/above this → green (charging) |
| `IDLE_LUX` | 50 | at/above this but below `CHARGE_LUX` → yellow (holding); below → red (draining) |
| `LOW_BATTERY` / `LOW_BATTERY_CLEAR` | 15 / 25 | low-battery warn / re-arm |

A desk lamp reads roughly 50 lux; daylight far more. These likely need
calibrating against your own keyboard and lighting.

### About the time-left estimate

The keyboard does **not** report time remaining — the applet derives it from the
charge trend (how fast % is dropping) and extrapolates to 0 %. It is **rough**,
especially right after start-up or a lighting change, and is clearly marked as
an estimate.

## Windows (C#)

No SDK needed — it compiles with the `csc` that ships with the .NET Framework.

### Install properly (recommended)

Double-click **`install.bat`**. It will ask for administrator rights (UAC),
compile the applet, install it into `C:\Program Files\K750Solar\`, add a Start
Menu shortcut, and register it to start with Windows. Then start it once from
the Start Menu ("K750 Solar"); from then on it starts automatically at login.

To remove it, run **`uninstall.bat`**.

### Build only (no install)

Double-click **`build.bat`** to just produce `K750Battery.exe` in this folder
(it deletes any old exe first and fails loudly if the app is still running or
the compile fails). The app registers its own auto-start the first time you run
it; you can also drop a shortcut to the exe in `shell:startup` manually.

## Linux / SteamOS (Python)

Install the dependencies once:

```bash
pip install hidapi pystray pillow
```

Run it:

```bash
python3 k750_solar_tray.py        # shows errors in the console
pythonw k750_solar_tray.py        # no console window (if pythonw is present)
```

On first run it writes `~/.config/autostart/k750-solar.desktop` so it starts at
login; toggle that from the **Start at login** menu item.

> **Second icon on Linux:** some tray backends (the AppIndicator /
> StatusNotifier one used by KDE/SteamOS) allow only one tray icon per process.
> When that's the case the applet falls back to a single battery icon, and the
> light level, charge state and estimate are shown in its menu and tooltip.

### Debug the light reading

```bash
python3 k750_solar_tray.py --debug
```

Prints every report the keyboard sends (device index, feature index, type byte,
data bytes). On Windows, use the **Log light data (15 s)** tray menu item — it
logs to `Desktop\k750_debug.log`.

## Diagnostics and updates

- **Save diagnostics report** writes `k750_diagnostics.txt` to the Desktop:
  version, platform, current state, thresholds, and the last ~50 raw HID reports.
  It contains no personal data and no tokens — attach it to a GitHub issue when
  reporting a problem. (`--debug` / "Log light data" still exist too.)
- **Update check**: the app asks GitHub once a day (and at launch) for the
  latest version tag and, if a newer one exists, shows a notification and a
  **Get update** menu item that opens the releases page. The check is
  best-effort and silent on failure (offline, rate-limited, etc.).
  - The update source is a set of constants at the top of each source file
    (`UPDATE_API` / `RELEASES_URL`), pointing at this project's GitHub repo — fork
    it and change those two constants to track your own fork instead.

## Notes

- `K750Battery.exe` is a build output and is **not** committed (see
  `.gitignore`); build it with `build.bat` or `install.bat`.
- `K750.ico` (the app icon, a sun + battery motif) is committed and embedded
  into the exe at build time (`/win32icon`), so it shows in the taskbar,
  Alt-Tab, shortcuts and Explorer. Regenerate it with
  `python3 tools/make_icon.py` (pure standard library, no Pillow needed).
- On Windows, close any Logitech Options / SetPoint software if the receiver
  cannot be opened.

# K750 Solar — user manual

This applet keeps an eye on your **Logitech K750 solar keyboard**. It sits in
the system tray and shows, at a glance, how charged the keyboard is and whether
there is enough light around it to keep it topped up.

There are two versions — one for **Windows**, one for **Linux / SteamOS**. They
look and behave the same; you only need the one for your computer.

## Installing

### Windows (recommended: the installer)

1. Copy the project folder onto the PC (e.g. `C:\Tools\K750Solar\`).
2. Double-click **`install.bat`** and allow the administrator prompt. It
   compiles the applet, installs it into `C:\Program Files\K750Solar\`, adds a
   **K750 Solar** Start Menu entry, and sets it to start with Windows.
3. Start it once from the Start Menu (search **K750 Solar**). After that it
   starts automatically each time you log in.

To remove it later, run **`uninstall.bat`**.

> Just want the plain `.exe` without installing? Double-click **`build.bat`**
> instead — it builds `K750Battery.exe` into the folder. If it says it can't
> delete the old exe, the applet is still running: quit it from the tray and
> run `build.bat` again.

### Linux / SteamOS

1. Copy `k750_solar_tray.py` onto the machine, e.g. into
   `/home/deck/k750-solar/`.
2. Install the three Python packages it needs (once):

   ```bash
   pip install hidapi pystray pillow
   ```

3. Start it:

   ```bash
   python3 /home/deck/k750-solar/k750_solar_tray.py
   ```

   On first run it sets itself to start at login automatically. You can turn
   that off from the **Start at login** menu item.

## Reading the tray

The applet shows **two icons**:

### Battery icon — how charged it is

Marked with a small **battery** symbol. A number from 0–100. Its colour runs
smoothly from **dark green when full**,
through **yellow around half**, to **red when nearly empty** — so you can judge
the level at a glance without reading the number. A grey `?` means no reading
yet (press any key on the keyboard, or its sun key, and wait a few seconds).

### Light icon — is there enough light?

Marked with a small **sun** symbol. Shows the current light level (in lux) where
the keyboard is. Its colour tells
you what the light is doing for the battery:

- **Green** — plenty of light; the keyboard is **charging**.
- **Yellow** — enough light to **hold steady** (it's not charging, but it's not
  draining either).
- **Red** — **too dim**; the battery is **draining**. Move the keyboard into
  brighter light. (A desk lamp is roughly 50 lux; a bright window during the
  day is far more.)

### Hover and menu

**Hover** over the battery icon for a one-line summary (battery %, lux, state,
and — when draining — the estimated time left). **Right-click** (Windows) or
click (Linux) either icon for the menu:

- **Battery** / **Light** / the **charge verdict** (charging / holding /
  draining).
- **Battery: ~3h 10m left** — appears only while draining; see the note below.
- **Check light now** — takes a fresh reading immediately.
- **Save diagnostics report** — saves a small text file to your Desktop you can
  attach when reporting a problem (see below).
- **Get update… / Check for updates** — checks for a newer version.
- **Start with Windows** / **Start at login** — turn automatic start on or off.
- **Show light icon** — hide the second icon if you only want the battery one.
- **Keep icons visible (Windows settings)…** — see below.
- **Quit** — closes the applet.

### Keeping the icons on the taskbar (Windows)

If the icons hide away under the little `^` arrow on the taskbar, that's a
Windows setting — an app isn't allowed to force itself to stay visible. Click
**Keep icons visible (Windows settings)…** in the menu to jump to the Taskbar
settings, find **K750Solar**, and switch it to "always show". It will then stay
put, including after updates.

> **On SteamOS / Linux**, the system tray may only allow one icon. If so, you'll
> see just the battery icon, and the light level, charge state and estimate
> appear in its menu and hover text instead.

## The time-left estimate

The keyboard can't tell us how long the battery will last, so the applet works
it out from how quickly the charge is dropping and projects forward. Treat it as
a **rough guide**, not a precise figure — it settles down the longer it runs and
can jump around when the lighting changes. It only appears while the battery is
draining (light icon red).

## Low-battery warning

When the battery drops to **15 % or below**, you get a notification once,
suggesting you move the keyboard into brighter light. It won't nag repeatedly —
it only warns again after the charge has recovered above 25 % and dropped low
again.

## Troubleshooting the light reading (debug log)

If the battery or light numbers look wrong:

- **Windows:** use the **Log light data (15 s)** menu item. It records for 15
  seconds to `Desktop\k750_debug.log`. During those 15 seconds, put the keyboard
  in bright light and press its sun key.
- **Linux / SteamOS:** start it from a terminal with
  `python3 k750_solar_tray.py --debug`; it prints every report to the console.

Send that log along when reporting a reading problem.

## Reporting a problem, and updates

- **Save diagnostics report** puts a file called `k750_diagnostics.txt` on your
  Desktop with the app's version, the current readings and the last few raw
  messages from the keyboard. It has no personal information in it — just attach
  it to a GitHub issue so the problem can be looked at.
- **Get update / Check for updates** checks GitHub for a newer version and, if
  one is available, offers to open the download page. If there's nothing newer
  (or you're offline) it simply does nothing.

## If it shows "Receiver not found"

Make sure the keyboard's small Logitech Unifying USB receiver is plugged in.
On Windows, close any Logitech Options / SetPoint software, which can hold the
receiver open and block the applet.

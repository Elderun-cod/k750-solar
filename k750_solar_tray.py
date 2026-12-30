"""K750 Solar tray applet (Linux / SteamOS).

Shows the Logitech K750 solar keyboard's battery and the current light level in
the system tray as two icons:
  * battery icon  - battery %, colour a gradient from dark green (full) to red (empty)
  * light icon    - light level (lux), colour = charge state:
                      red    = too dim, battery draining (shows a rough time-left estimate)
                      yellow = enough light to hold the battery idle
                      green  = enough light to charge (and charging)

It warns when the battery is low, and registers itself to start at login.

Install once:   pip install hidapi pystray pillow
Run (no console): pythonw k750_solar_tray.py   (or: python3 k750_solar_tray.py &)
Run (see errors): python3 k750_solar_tray.py
Debug the light reading: python3 k750_solar_tray.py --debug
  Prints every report the keyboard sends (feature, type byte, data bytes).

Note on the second (light) icon: some Linux tray backends (the AppIndicator /
StatusNotifier one used by KDE/SteamOS) only allow a single tray icon per
process. When that is the case the applet falls back to one icon (battery), and
the light level, charge state and time estimate are shown in that icon's menu
and tooltip instead.

How the keyboard reports:
  The K750 sends a battery + light reading on its own roughly every 90 s, and
  immediately when you press its Light-Check (sun) key. This applet also asks
  the keyboard for a fresh reading every few seconds. If a value looks stale,
  press the sun key or use "Check light now".
"""

import hid, time, threading, sys, os, shutil, subprocess, colorsys, shlex
import collections, json, platform, webbrowser
import urllib.request
import pystray
from PIL import Image, ImageDraw, ImageFont

# ---- Settings you can tune -------------------------------------------------
LOW_BATTERY = 15        # warn at or below this %
LOW_BATTERY_CLEAR = 25  # re-arm the warning once it climbs back above this %
CHARGE_LUX = 100        # light at/above this (lux): charging (green)
IDLE_LUX = 50           # at/above this but below CHARGE_LUX: holding idle (yellow); below: draining (red)
POLL_SECS = 4           # how often to ask the keyboard for a fresh reading
# ---------------------------------------------------------------------------

VERSION = "0.5.0"

# ---- Update source (public GitHub release channel) -------------------------
# Stable build: checks and self-updates from the public GitHub releases of
# Elderun-cod/k750-solar. The repo is public, so no token is needed.
UPDATE_API = "https://api.github.com/repos/Elderun-cod/k750-solar"
RELEASES_URL = "https://github.com/Elderun-cod/k750-solar/releases"
RAW_SCRIPT_URL = "https://raw.githubusercontent.com/Elderun-cod/k750-solar/%s/k750_solar_tray.py"
UPDATE_CHECK_SECS = 24 * 3600
# ---------------------------------------------------------------------------

LOGI = 0x046D
RECEIVER_PIDS = {0xC52B, 0xC532, 0xC534}
SOLAR = 0x4301
SW_ID = 0x07
DEBUG = "--debug" in sys.argv

AUTOSTART = os.path.expanduser("~/.config/autostart/k750-solar.desktop")
CONFIG = os.path.expanduser("~/.config/k750-solar.conf")

state = {
    "battery": None,
    "lux": None,
    "status": "Searching for K750...",
    "run": True,
    "low_warned": False,
    "poll": False,     # set True to request an immediate reading
    "show_light": True,
    "est_base_bat": None,
    "est_base_time": 0.0,
    "est_text": None,
}

battery_icon = None
light_icon = None   # None when the backend allows only one icon

recent_reports = collections.deque(maxlen=50)   # rolling raw-report log for diagnostics
update_available = {"version": None}


# ---- Config / autostart ----------------------------------------------------
def load_config():
    try:
        with open(CONFIG) as f:
            for line in f:
                if line.strip() == "show_light=0":
                    state["show_light"] = False
    except Exception:
        pass


def save_config():
    try:
        os.makedirs(os.path.dirname(CONFIG), exist_ok=True)
        with open(CONFIG, "w") as f:
            f.write("show_light=%d\n" % (1 if state["show_light"] else 0))
    except Exception:
        pass


def autostart_enabled():
    return os.path.exists(AUTOSTART)


def set_autostart(on):
    try:
        if on:
            os.makedirs(os.path.dirname(AUTOSTART), exist_ok=True)
            script = os.path.abspath(__file__)
            exec_cmd = "%s %s" % (shlex.quote(sys.executable), shlex.quote(script))
            with open(AUTOSTART, "w") as f:
                f.write("[Desktop Entry]\n"
                        "Type=Application\n"
                        "Name=K750 Solar\n"
                        "Exec=%s\n"
                        "X-GNOME-Autostart-enabled=true\n" % exec_cmd)
        elif os.path.exists(AUTOSTART):
            os.remove(AUTOSTART)
    except Exception:
        pass


# ---- Colours / text --------------------------------------------------------
def charge_state():
    lux = state["lux"]
    if lux is None:
        return -1
    if lux >= CHARGE_LUX:
        return 2
    if lux >= IDLE_LUX:
        return 1
    return 0


def charging(lux):
    return lux is not None and lux >= CHARGE_LUX


def lux_text(lux):
    if lux is None:
        return "?"
    if lux < 1000:
        return str(lux)
    return "%dk" % (lux // 1000)


def battery_color(b):
    if b is None:
        return (90, 90, 90)
    bb = max(0, min(100, b))
    r, g, bl = colorsys.hsv_to_rgb((120.0 * bb / 100.0) / 360.0, 0.85, 0.72)
    return (int(r * 255), int(g * 255), int(bl * 255))


def light_color():
    st = charge_state()
    if st == 2:
        return (30, 140, 60)
    if st == 1:
        return (200, 140, 0)
    if st == 0:
        return (200, 40, 40)
    return (90, 90, 90)


def state_word():
    st = charge_state()
    return {2: "charging", 1: "holding", 0: "draining"}.get(st, "unknown")


def format_duration(hours):
    if hours is None or hours < 0:
        return None
    if hours >= 240:
        return "~%dd left" % int(hours / 24)
    total = int(round(hours * 60))
    h, m = total // 60, total % 60
    return "~%dh %dm left" % (h, m) if h > 0 else "~%dm left" % m


def update_estimate():
    b = state["battery"]
    if b is None:
        state["est_text"] = None
        return
    st = charge_state()
    base = state["est_base_bat"]
    if st == 2 or base is None or b > base:
        state["est_base_bat"] = b
        state["est_base_time"] = time.time()
        state["est_text"] = None if st == 2 else "estimating\u2026"
        return
    if b < base:
        elapsed_h = (time.time() - state["est_base_time"]) / 3600.0
        if elapsed_h >= 0.1:
            rate = (base - b) / elapsed_h    # %/hour
            if rate > 0:
                state["est_text"] = format_duration(b / rate)
        elif state["est_text"] is None:
            state["est_text"] = "estimating\u2026"


# ---- Icons -----------------------------------------------------------------
def draw_glyph(d, glyph):
    # Small identifier glyph, top-left, white. 1 = battery, 2 = sun.
    if glyph == 1:
        d.rectangle([4, 4, 22, 14], outline="white", width=2)
        d.rectangle([22, 7, 26, 11], fill="white")
    elif glyph == 2:
        import math
        cx, cy, r = 11, 10, 5
        d.ellipse([cx - r, cy - r, cx + r, cy + r], fill="white")
        for k in range(8):
            a = k * math.pi / 4
            d.line([cx + math.cos(a) * (r + 2), cy + math.sin(a) * (r + 2),
                    cx + math.cos(a) * (r + 5), cy + math.sin(a) * (r + 5)],
                   fill="white", width=2)


def make_icon(text, color, glyph=0):
    img = Image.new("RGB", (64, 64), color)
    d = ImageDraw.Draw(img)
    draw_glyph(d, glyph)
    try:
        font = ImageFont.truetype("DejaVuSans-Bold.ttf", 36 if len(text) < 3 else 28)
    except Exception:
        try:
            font = ImageFont.truetype("arialbd.ttf", 36 if len(text) < 3 else 28)
        except Exception:
            font = ImageFont.load_default()
    d.text((32, 37), text, fill="white", font=font, anchor="mm")
    return img


# ---- Menu line callables ---------------------------------------------------
def battery_line(item=None):
    b = state["battery"]
    return "Battery: %d%%" % b if b is not None else state["status"]


def light_line(item=None):
    lux = state["lux"]
    return "Light: %d lux" % lux if lux is not None else "Light: unknown"


def charge_line(item=None):
    st = charge_state()
    return {2: "Enough light \u2013 charging",
            1: "Holding \u2013 light keeps it idle",
            0: "Too dim \u2013 draining"}.get(st, "Charging: unknown")


def estimate_line(item=None):
    return "Battery: %s" % state["est_text"] if state["est_text"] else ""


def estimate_visible(item=None):
    return charge_state() == 0 and bool(state["est_text"])


# ---- Notifications ---------------------------------------------------------
def notify(icon, message, title="K750"):
    try:
        icon.notify(message, title)
        return
    except Exception:
        pass
    if sys.platform.startswith("linux") and shutil.which("notify-send"):
        try:
            subprocess.Popen(["notify-send", title, message])
        except Exception:
            pass


# ---- Refresh both icons ----------------------------------------------------
def refresh():
    update_estimate()
    b = state["battery"]
    st = charge_state()
    word = state_word()

    if battery_icon is not None:
        if b is None:
            battery_icon.icon = make_icon("?", (90, 90, 90), 1)
            battery_icon.title = state["status"]
        else:
            battery_icon.icon = make_icon(str(b), battery_color(b), 1)
            lux = state["lux"]
            if lux is None:
                battery_icon.title = "K750 battery: %d%%" % b
            else:
                tip = "K750 %d%% \u00b7 %d lux \u00b7 %s" % (b, lux, word)
                if st == 0 and state["est_text"]:
                    tip += " \u00b7 " + state["est_text"]
                battery_icon.title = tip

    if light_icon is not None:
        lux = state["lux"]
        if lux is None:
            light_icon.icon = make_icon("?", (90, 90, 90), 2)
            light_icon.title = "Light: unknown"
        else:
            light_icon.icon = make_icon(lux_text(lux), light_color(), 2)
            light_icon.title = "Light: %d lux (%s)" % (lux, word)

    # Low-battery warning, with hysteresis so it fires once per drain.
    if b is not None:
        if b <= LOW_BATTERY and not state["low_warned"]:
            state["low_warned"] = True
            hint = "" if st == 2 else " Move it into brighter light."
            notify(battery_icon, "Battery at %d%%.%s" % (b, hint), "K750 battery low")
        elif b >= LOW_BATTERY_CLEAR:
            state["low_warned"] = False


# ---- HID -------------------------------------------------------------------
def open_receiver():
    for d in hid.enumerate(LOGI, 0):
        if d["product_id"] in RECEIVER_PIDS and d["usage_page"] == 0xFF00 and d["usage"] == 0x0002:
            h = hid.device()
            h.open_path(d["path"])
            h.set_nonblocking(True)
            return h
    return None


def find_feature_index(h, dev, fid, timeout=1.0):
    h.write(bytes([0x11, dev, 0x00, SW_ID, fid >> 8, fid & 0xFF] + [0] * 14))
    end = time.time() + timeout
    while time.time() < end:
        r = h.read(20)
        if r and r[0] == 0x11 and r[1] == dev and r[2] == 0x00 and (r[3] & 0x0F) == SW_ID:
            return r[4] or None
        time.sleep(0.01)
    return None


def request_reading(h, dev, idx):
    try:
        h.write(bytes([0x11, dev, idx, (0 << 4) | SW_ID, 0x01, 0x01] + [0] * 14))
    except Exception:
        pass


def worker():
    h, idx = None, {}
    last_poll = 0.0
    while state["run"]:
        try:
            if h is None:
                h = open_receiver()
                if h is None:
                    state["status"] = "Receiver not found"
                    refresh()
                    time.sleep(5)
                    continue
            if not idx:
                for dev in range(1, 7):
                    fi = find_feature_index(h, dev, SOLAR)
                    if fi:
                        idx[dev] = fi
                if not idx:
                    state["status"] = "K750 not found - press a key"
                    refresh()
                    time.sleep(5)
                    continue
                state["status"] = "Waiting for K750 report (up to ~90 s)..."
                refresh()

            now = time.time()
            if state["poll"] or now - last_poll >= POLL_SECS:
                state["poll"] = False
                last_poll = now
                for dev, i in idx.items():
                    request_reading(h, dev, i)

            r = h.read(20)
            if r and r[0] == 0x11 and r[1] in idx:
                data = r[4:]
                rep = "dev=%d feat=0x%02X type=0x%02X data=%s" % (
                    r[1], r[2], r[3], " ".join("%02X" % x for x in data[:12]))
                recent_reports.append(time.strftime("%H:%M:%S ") + rep)
                if DEBUG:
                    print(rep)
                # Only device-initiated solar reports carry real data. Those use
                # software-id 0 in the type byte (0x10/0x00/0x20); a type byte whose
                # low nibble is our SW_ID is just the keyboard echoing our poll
                # request (data 01 01 ...), which must not overwrite the reading.
                if (idx.get(r[1]) == r[2] and (r[3] & 0x0F) == 0
                        and 0 <= data[0] <= 100):
                    state["battery"] = data[0]
                    state["lux"] = (data[1] << 8) | data[2]
                    refresh()
            time.sleep(0.05)
        except Exception as e:
            state["status"] = "Error: %s" % e
            refresh()
            h, idx = None, {}
            time.sleep(5)


# ---- Menu actions ----------------------------------------------------------
def check_now(icon, item):
    state["poll"] = True


def toggle_autostart(icon, item):
    set_autostart(not autostart_enabled())


def toggle_show_light(icon, item):
    state["show_light"] = not state["show_light"]
    save_config()
    if light_icon is not None:
        light_icon.visible = state["show_light"]


def quit_app(icon, item):
    state["run"] = False
    if light_icon is not None:
        try:
            light_icon.stop()
        except Exception:
            pass
    if battery_icon is not None:
        battery_icon.stop()


# ---- Diagnostics report ----------------------------------------------------
def save_diagnostics(icon=None, item=None):
    """Write a scrubbed diagnostics file the user can attach to a GitHub issue.
    Contains only the app state and raw HID reports - no personal data, no tokens."""
    try:
        lines = [
            "K750 Solar diagnostics",
            "version: %s" % VERSION,
            "platform: %s %s / python %s" % (platform.system(), platform.release(),
                                             platform.python_version()),
            "time: %s" % time.strftime("%Y-%m-%d %H:%M:%S"),
            "",
            "battery: %s" % state["battery"],
            "lux: %s" % state["lux"],
            "charge_state: %s" % state_word(),
            "estimate: %s" % state["est_text"],
            "thresholds: CHARGE_LUX=%d IDLE_LUX=%d" % (CHARGE_LUX, IDLE_LUX),
            "two_icons: %s" % (light_icon is not None),
            "autostart: %s" % autostart_enabled(),
            "status: %s" % state["status"],
            "",
            "recent reports (newest last):",
        ]
        lines.extend(recent_reports)
        dest_dir = os.path.expanduser("~/Desktop")
        if not os.path.isdir(dest_dir):
            dest_dir = os.path.expanduser("~")
        path = os.path.join(dest_dir, "k750_diagnostics.txt")
        with open(path, "w") as f:
            f.write("\n".join(lines) + "\n")
        notify(battery_icon, "Saved to %s\nAttach it to a GitHub issue." % path,
               "K750 diagnostics")
    except Exception as e:
        notify(battery_icon, "Diagnostics error: %s" % e, "K750")


# ---- Update check / self-update (public GitHub release channel) ------------
def parse_ver(s):
    s = (s or "").lstrip("vV").split("-")[0]
    parts = (s.split(".") + ["0", "0", "0"])[:3]
    try:
        return tuple(int(x) for x in parts)
    except Exception:
        return (0, 0, 0)


def _http_get(url, timeout=8):
    req = urllib.request.Request(url, headers={"User-Agent": "k750-solar/%s" % VERSION})
    return urllib.request.urlopen(req, timeout=timeout)


def check_update_once():
    # Best-effort: an untrusted TLS cert or being offline lands here quietly and
    # simply reports no update. The repo is public, so no token is needed.
    try:
        with _http_get(UPDATE_API + "/releases?per_page=20") as resp:
            rels = json.load(resp)
        best = None
        for rel in rels:
            if rel.get("draft") or rel.get("prerelease"):
                continue
            tag = rel.get("tag_name") or rel.get("name") or ""
            v = parse_ver(tag)
            if best is None or v > best[0]:
                best = (v, tag)
        if best and best[0] > parse_ver(VERSION):
            if update_available["version"] != best[1]:
                update_available["version"] = best[1]
                notify(battery_icon,
                       "Version %s is available \u2013 use the menu to update." % best[1],
                       "K750 update")
            return True
    except Exception:
        pass
    return False


def update_checker():
    while state["run"]:
        check_update_once()
        for _ in range(UPDATE_CHECK_SECS):
            if not state["run"]:
                return
            time.sleep(1)


def update_line(item=None):
    v = update_available["version"]
    return "Update to %s" % v if v else "Check for updates"


def apply_update():
    """Self-update: fetch the released script for the available tag from GitHub,
    replace this file in place, and restart. No-op without a known newer
    version."""
    tag = update_available["version"]
    if not tag:
        return
    try:
        with _http_get(RAW_SCRIPT_URL % tag, timeout=30) as resp:
            new_src = resp.read()
        if b"K750 Solar tray applet" not in new_src[:400]:
            raise ValueError("downloaded file does not look like the applet")
        script = os.path.abspath(__file__)
        tmp = script + ".new"
        with open(tmp, "wb") as f:
            f.write(new_src)
        os.replace(tmp, script)
        notify(battery_icon, "Updated to %s \u2013 restarting." % tag, "K750 update")
        state["run"] = False
        os.execv(sys.executable, [sys.executable, script] + sys.argv[1:])
    except Exception as e:
        notify(battery_icon, "Update failed: %s" % e, "K750 update")


def do_update(icon, item):
    if update_available["version"]:
        threading.Thread(target=apply_update, daemon=True).start()
    else:
        threading.Thread(target=check_update_once, daemon=True).start()


def build_menu():
    return pystray.Menu(
        pystray.MenuItem(battery_line, None, enabled=False),
        pystray.MenuItem(light_line, None, enabled=False),
        pystray.MenuItem(charge_line, None, enabled=False),
        pystray.MenuItem(estimate_line, None, enabled=False, visible=estimate_visible),
        pystray.Menu.SEPARATOR,
        pystray.MenuItem("Check light now", check_now),
        pystray.MenuItem("Save diagnostics report", save_diagnostics),
        pystray.MenuItem(update_line, do_update),
        pystray.Menu.SEPARATOR,
        pystray.MenuItem("Start at login", toggle_autostart,
                         checked=lambda item: autostart_enabled()),
        pystray.MenuItem("Show light icon", toggle_show_light,
                         checked=lambda item: state["show_light"]),
        pystray.MenuItem("Quit", quit_app),
    )


def main():
    global battery_icon, light_icon
    load_config()
    # Register to start at login automatically whenever run.
    set_autostart(True)

    menu = build_menu()
    battery_icon = pystray.Icon("k750", make_icon("?", (90, 90, 90), 1), "K750 battery", menu=menu)
    light_icon = pystray.Icon("k750light", make_icon("?", (90, 90, 90), 2), "K750 light", menu=menu)
    light_icon.visible = state["show_light"]

    # Try to run the light icon as a second, detached tray icon. Some Linux
    # backends (AppIndicator) don't support a second icon; fall back to one.
    try:
        light_icon.run_detached()
    except Exception:
        light_icon = None

    threading.Thread(target=worker, daemon=True).start()
    threading.Thread(target=update_checker, daemon=True).start()
    battery_icon.run()


if __name__ == "__main__":
    main()

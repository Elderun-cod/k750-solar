using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

// K750 Solar tray applet (Windows).
// Shows the Logitech K750 solar keyboard's battery and light level in the tray
// as TWO icons (battery % and light/lux), warns on low battery, estimates time
// to empty when draining, and registers itself to start with Windows.
class K750Battery
{
    const ushort LOGI = 0x046D;
    const ushort SOLAR = 0x4301;
    const byte SWID = 0x07;

    // ---- Settings you can tune ----
    const int LOW_BATTERY = 15;        // warn at or below this %
    const int LOW_BATTERY_CLEAR = 25;  // re-arm the warning above this %
    const int CHARGE_LUX = 100;        // light at/above this (lux): charging (green)
    const int IDLE_LUX = 50;           // at/above this but below CHARGE_LUX: holding idle (yellow); below: draining (red)
    const int POLL_MS = 4000;          // how often to ask the keyboard for a reading
    // -------------------------------

    const string VERSION = "0.5.0";
    // ---- Update source (public GitHub release channel) ----
    // Stable build: checks and self-updates from the public GitHub releases of
    // Elderun-cod/k750-solar. The repo is public, so no token is needed.
    const string UPDATE_API = "https://api.github.com/repos/Elderun-cod/k750-solar";
    const string RELEASES_URL = "https://github.com/Elderun-cod/k750-solar/releases";
    const string ASSET_NAME = "K750Battery.exe";
    const string ASSET_DL = "https://github.com/Elderun-cod/k750-solar/releases/download/"; // + <tag>/<ASSET_NAME>

    const string APP_NAME = "K750Solar";                       // registry Run value name
    const string REG_RUN = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string REG_APP = @"Software\K750Solar";              // our own prefs

    [StructLayout(LayoutKind.Sequential)] struct SP_DID { public int cbSize; public Guid Guid; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct HIDD_ATTR { public int Size; public ushort Vid; public ushort Pid; public ushort Ver; }
    [StructLayout(LayoutKind.Sequential)] struct HIDP_CAPS {
        public ushort Usage, UsagePage, InLen, OutLen, FeatLen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort N1, N2, N3, N4, N5, N6, N7, N8, N9, N10;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTR a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS c);
    [DllImport("setupapi.dll")] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr h, int f);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DID did);
    [DllImport("setupapi.dll", CharSet = CharSet.Auto)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DID did, IntPtr detail, int size, out int req, IntPtr dd);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, byte[] buf, uint n, out uint read, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, byte[] buf, uint n, out uint written, IntPtr ov);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    static volatile int battery = -1;
    static volatile int lux = -1;
    static string status = "Searching for K750...";
    static volatile bool run = true;
    static volatile bool pollNow = false;
    static readonly int[] featIdx = new int[7];

    // Debug: when on, every report from the keyboard is appended to a log file.
    static volatile bool debugLog = false;
    static string debugFile = null;
    static readonly object logLock = new object();

    // Rolling raw-report log for the diagnostics report, and the latest newer
    // version tag found by the update check (null if none / up to date).
    static readonly Queue<string> recent = new Queue<string>();
    static readonly object recentLock = new object();
    static volatile string updateVersion = null;

    static void AddReport(string s)
    {
        lock (recentLock) { recent.Enqueue(s); while (recent.Count > 50) recent.Dequeue(); }
    }

    // Battery time-remaining estimate (derived from the charge trend; rough).
    static int estBaseBat = -1;
    static DateTime estBaseTime;
    static string estText = null;

    static string HexData(byte[] r)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 4; i < 16 && i < r.Length; i++) sb.Append(r[i].ToString("X2")).Append(' ');
        return sb.ToString().Trim();
    }

    // Charge state from the light level: 2 green (charging), 1 yellow (holding
    // idle), 0 red (draining), -1 unknown.
    static int ChargeState()
    {
        if (lux < 0) return -1;
        if (lux >= CHARGE_LUX) return 2;
        if (lux >= IDLE_LUX) return 1;
        return 0;
    }

    static string LuxText(int lx)
    {
        if (lx < 0) return "?";
        if (lx < 1000) return lx.ToString();
        return (lx / 1000) + "k";
    }

    // HSV -> RGB, h in [0,360).
    static Color Hsv(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c, r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return Color.FromArgb((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
    }

    // Battery icon colour: continuous gradient, dark green (full) -> red (empty).
    static Color BatteryColor(int b)
    {
        if (b < 0) return Color.Gray;
        int bb = b < 0 ? 0 : b > 100 ? 100 : b;
        return Hsv(120.0 * bb / 100.0, 0.85, 0.72);
    }

    // Light icon colour: red draining / yellow holding / green charging.
    static Color LightColor()
    {
        switch (ChargeState())
        {
            case 2: return Color.FromArgb(30, 140, 60);
            case 1: return Color.FromArgb(200, 140, 0);
            case 0: return Color.FromArgb(200, 40, 40);
            default: return Color.Gray;
        }
    }

    static string FormatDuration(double hours)
    {
        if (hours < 0) return null;
        if (hours >= 240) return "~" + (int)(hours / 24) + "d left";
        int totalMin = (int)Math.Round(hours * 60);
        int h = totalMin / 60, m = totalMin % 60;
        if (h > 0) return "~" + h + "h " + m + "m left";
        return "~" + m + "m left";
    }

    // Keep a baseline (time, battery%) that resets whenever the battery rises
    // (gained charge). While it falls, extrapolate the observed %/hour to 0 %.
    static void UpdateEstimate()
    {
        int b = battery;
        if (b < 0) { estText = null; return; }
        int st = ChargeState();
        if (st == 2 || estBaseBat < 0 || b > estBaseBat)
        {
            estBaseBat = b; estBaseTime = DateTime.UtcNow;
            estText = (st == 2) ? null : "estimating\u2026";
            return;
        }
        if (b < estBaseBat)
        {
            double hoursElapsed = (DateTime.UtcNow - estBaseTime).TotalHours;
            if (hoursElapsed >= 0.1)
            {
                double ratePerHour = (estBaseBat - b) / hoursElapsed;
                if (ratePerHour > 0) estText = FormatDuration(b / ratePerHour);
            }
            else if (estText == null) estText = "estimating\u2026";
        }
    }

    // ---- Autostart (per-user, no admin) ----
    static bool IsAutostart()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(REG_RUN, false))
            return k != null && k.GetValue(APP_NAME) != null;
    }

    static void SetAutostart(bool on)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(REG_RUN, true) ?? Registry.CurrentUser.CreateSubKey(REG_RUN))
            {
                if (on) k.SetValue(APP_NAME, "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue(APP_NAME, false);
            }
        }
        catch { }
    }

    static bool GetShowLightPref()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(REG_APP, false))
                if (k != null) { object v = k.GetValue("ShowLight"); if (v != null) return Convert.ToInt32(v) != 0; }
        }
        catch { }
        return true;
    }

    static void SetShowLightPref(bool on)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(REG_APP, true) ?? Registry.CurrentUser.CreateSubKey(REG_APP))
                k.SetValue("ShowLight", on ? 1 : 0, RegistryValueKind.DWord);
        }
        catch { }
    }

    // ---- Diagnostics report ----
    // Writes a scrubbed file the user can attach to a GitHub issue: app state
    // and raw HID reports only - no personal data, no tokens.
    static void SaveDiagnostics()
    {
        try
        {
            int st = ChargeState();
            string word = st == 2 ? "charging" : st == 1 ? "holding" : st == 0 ? "draining" : "unknown";
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("K750 Solar diagnostics");
            sb.AppendLine("version: " + VERSION);
            sb.AppendLine("platform: " + Environment.OSVersion.VersionString);
            sb.AppendLine("time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine();
            sb.AppendLine("battery: " + battery);
            sb.AppendLine("lux: " + lux);
            sb.AppendLine("charge_state: " + word);
            sb.AppendLine("estimate: " + (estText ?? "-"));
            sb.AppendLine("thresholds: CHARGE_LUX=" + CHARGE_LUX + " IDLE_LUX=" + IDLE_LUX);
            sb.AppendLine("autostart: " + IsAutostart());
            sb.AppendLine("status: " + status);
            sb.AppendLine();
            sb.AppendLine("recent reports (newest last):");
            lock (recentLock) foreach (string s in recent) sb.AppendLine(s);
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "k750_diagnostics.txt");
            File.WriteAllText(path, sb.ToString());
            trayBat.BalloonTipTitle = "K750 diagnostics";
            trayBat.BalloonTipText = "Saved to " + path + " - attach it to a GitHub issue.";
            trayBat.ShowBalloonTip(6000);
        }
        catch (Exception e)
        {
            trayBat.BalloonTipTitle = "K750 diagnostics";
            trayBat.BalloonTipText = "Error: " + e.Message;
            trayBat.ShowBalloonTip(5000);
        }
    }

    // ---- Update check ----
    static int[] ParseVer(string s)
    {
        if (s == null) s = "";
        s = s.TrimStart('v', 'V');
        int dash = s.IndexOf('-'); if (dash >= 0) s = s.Substring(0, dash);
        string[] p = s.Split('.');
        int[] o = new int[3];
        for (int i = 0; i < 3; i++) { int v = 0; if (i < p.Length) int.TryParse(p[i], out v); o[i] = v; }
        return o;
    }

    static bool Newer(int[] a, int[] b)
    {
        for (int i = 0; i < 3; i++) if (a[i] != b[i]) return a[i] > b[i];
        return false;
    }

    // Best-effort: an untrusted TLS cert or being offline ends up in the catch
    // and simply reports no update. The repo is public, so no token is needed.
    static void CheckUpdateOnce()
    {
        try
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            using (WebClient wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "k750-solar/" + VERSION);
                string json = wc.DownloadString(UPDATE_API + "/releases?per_page=20");
                int[] best = ParseVer(VERSION);
                string bestName = null;
                foreach (Match m in Regex.Matches(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\""))
                {
                    int[] v = ParseVer(m.Groups[1].Value);
                    if (Newer(v, best)) { best = v; bestName = m.Groups[1].Value; }
                }
                if (bestName != null && updateVersion != bestName)
                {
                    updateVersion = bestName;
                    trayBat.BalloonTipTitle = "K750 update";
                    trayBat.BalloonTipText = "Version " + bestName + " is available \u2013 open the menu to update.";
                    trayBat.ShowBalloonTip(6000);
                }
            }
        }
        catch { }
    }

    // Self-update: download the exe asset for the newest GitHub release, then
    // hand off to a small batch script that waits for us to exit, swaps the exe
    // in place and relaunches. No-op without a known newer version.
    static void ApplyUpdate()
    {
        string tag = updateVersion;
        if (tag == null) { Thread th = new Thread(CheckUpdateOnce); th.IsBackground = true; th.Start(); return; }
        try
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            string newExe = Path.Combine(Path.GetTempPath(), "K750Battery_new.exe");
            using (WebClient wc = new WebClient())
            {
                wc.Headers.Add("User-Agent", "k750-solar/" + VERSION);
                wc.DownloadFile(ASSET_DL + tag + "/" + ASSET_NAME, newExe);
            }
            byte[] head = new byte[2];
            using (FileStream fs = File.OpenRead(newExe)) fs.Read(head, 0, 2);
            if (head[0] != (byte)'M' || head[1] != (byte)'Z')
                throw new Exception("downloaded file is not an executable");

            string target = Application.ExecutablePath;
            int pid = System.Diagnostics.Process.GetCurrentProcess().Id;
            string bat = Path.Combine(Path.GetTempPath(), "k750_update.bat");
            File.WriteAllText(bat,
                "@echo off\r\n" +
                ":wait\r\n" +
                "tasklist /fi \"PID eq " + pid + "\" | find \"" + pid + "\" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)\r\n" +
                "copy /y \"" + newExe + "\" \"" + target + "\" >nul\r\n" +
                "start \"\" \"" + target + "\"\r\n" +
                "del \"" + newExe + "\" >nul 2>&1\r\n" +
                "del \"%~f0\" >nul 2>&1\r\n");
            System.Diagnostics.ProcessStartInfo psi =
                new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c \"" + bat + "\"");
            psi.CreateNoWindow = true; psi.UseShellExecute = false;
            System.Diagnostics.Process.Start(psi);
            run = false;
            trayBat.Visible = false;
            if (trayLight != null) trayLight.Visible = false;
            Application.Exit();
        }
        catch (Exception e)
        {
            trayBat.BalloonTipTitle = "K750 update";
            trayBat.BalloonTipText = "Update failed: " + e.Message;
            trayBat.ShowBalloonTip(6000);
        }
    }

    static void UpdateChecker()
    {
        while (run)
        {
            CheckUpdateOnce();
            for (int i = 0; i < 24 * 3600 && run; i++) Thread.Sleep(1000);
        }
    }

    // ---- HID receiver ----
    static string FindReceiverPath()
    {
        Guid g; HidD_GetHidGuid(out g);
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);
        string found = null;
        for (int i = 0; found == null; i++)
        {
            SP_DID did = new SP_DID(); did.cbSize = Marshal.SizeOf(typeof(SP_DID));
            if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref did)) break;
            int req;
            SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out req, IntPtr.Zero);
            IntPtr buf = Marshal.AllocHGlobal(req);
            Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
            if (SetupDiGetDeviceInterfaceDetail(set, ref did, buf, req, out req, IntPtr.Zero))
            {
                string path = Marshal.PtrToStringAuto(new IntPtr(buf.ToInt64() + 4));
                SafeFileHandle h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (!h.IsInvalid)
                {
                    HIDD_ATTR a = new HIDD_ATTR(); a.Size = Marshal.SizeOf(typeof(HIDD_ATTR));
                    IntPtr pp;
                    if (HidD_GetAttributes(h, ref a) && a.Vid == LOGI && (a.Pid == 0xC52B || a.Pid == 0xC532 || a.Pid == 0xC534)
                        && HidD_GetPreparsedData(h, out pp))
                    {
                        HIDP_CAPS caps;
                        if (HidP_GetCaps(pp, out caps) >= 0 && caps.UsagePage == 0xFF00 && caps.Usage == 0x0002) found = path;
                        HidD_FreePreparsedData(pp);
                    }
                }
                h.Close();
            }
            Marshal.FreeHGlobal(buf);
        }
        SetupDiDestroyDeviceInfoList(set);
        return found;
    }

    // Ask the keyboard (device d) for a battery+light report. Harmless if ignored.
    static void RequestReading(SafeFileHandle wr, int d)
    {
        byte[] m = new byte[20];
        m[0] = 0x11; m[1] = (byte)d; m[2] = (byte)featIdx[d]; m[3] = SWID; m[4] = 0x01; m[5] = 0x01;
        uint w; WriteFile(wr, m, 20, out w, IntPtr.Zero);
    }

    static void Worker()
    {
        while (run)
        {
            try
            {
                string path = FindReceiverPath();
                if (path == null) { status = "Receiver not found"; Thread.Sleep(5000); continue; }
                SafeFileHandle rd = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                SafeFileHandle wr = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (rd.IsInvalid || wr.IsInvalid) { status = "Cannot open receiver (close Logitech software)"; Thread.Sleep(5000); continue; }
                Array.Clear(featIdx, 0, featIdx.Length);
                status = "Looking for K750...";
                Thread reader = new Thread(delegate() { ReadLoop(rd); });
                reader.IsBackground = true; reader.Start();
                int lastPoll = 0;
                while (run && reader.IsAlive)
                {
                    bool any = false;
                    for (int d = 1; d <= 6; d++) if (featIdx[d] != 0) any = true;
                    if (!any)
                    {
                        for (int d = 1; d <= 6; d++)
                        {
                            byte[] m = new byte[20];
                            m[0] = 0x11; m[1] = (byte)d; m[2] = 0x00; m[3] = SWID; m[4] = SOLAR >> 8; m[5] = SOLAR & 0xFF;
                            uint w; WriteFile(wr, m, 20, out w, IntPtr.Zero);
                            Thread.Sleep(150);
                        }
                        if (battery < 0) status = "Press Light-check key / wait ~90 s";
                        Thread.Sleep(2000);
                    }
                    else
                    {
                        int now = Environment.TickCount;
                        if (pollNow || now - lastPoll >= POLL_MS)
                        {
                            pollNow = false; lastPoll = now;
                            for (int d = 1; d <= 6; d++) if (featIdx[d] != 0) RequestReading(wr, d);
                        }
                        Thread.Sleep(500);
                    }
                }
                rd.Close(); wr.Close();
            }
            catch (Exception e) { status = "Error: " + e.Message; Thread.Sleep(5000); }
        }
    }

    static void ReadLoop(SafeFileHandle rd)
    {
        byte[] r = new byte[20];
        while (run)
        {
            uint n;
            if (!ReadFile(rd, r, 20, out n, IntPtr.Zero)) return;
            if (n < 7 || r[0] != 0x11 || r[1] < 1 || r[1] > 6) continue;
            int dev = r[1];
            string rep = string.Format("{0} dev={1} feat=0x{2:X2} type=0x{3:X2} data={4}",
                DateTime.Now.ToString("HH:mm:ss"), dev, r[2], r[3], HexData(r));
            AddReport(rep);
            if (debugLog && debugFile != null)
            {
                try { lock (logLock) File.AppendAllText(debugFile, rep + Environment.NewLine); }
                catch { }
            }
            if (r[2] == 0x00 && (r[3] & 0x0F) == SWID) { if (r[4] != 0) featIdx[dev] = r[4]; continue; }
            // Only device-initiated solar reports carry real data. Those use
            // software-id 0 in the type byte (0x10/0x00/0x20); a type byte whose
            // low nibble is our SWID is just the keyboard echoing our poll request
            // (data 01 01 ...), which must not overwrite the reading.
            if (featIdx[dev] != 0 && r[2] == featIdx[dev] && (r[3] & 0x0F) == 0)
            {
                if (r[4] <= 100) { battery = r[4]; lux = (r[5] << 8) | r[6]; }
            }
        }
    }

    // Small identifier glyph in the top-left corner: 1 = battery, 2 = sun.
    static void DrawGlyph(Graphics g, int glyph)
    {
        using (Pen p = new Pen(Color.White, 1.4f))
        using (SolidBrush b = new SolidBrush(Color.White))
        {
            if (glyph == 1)            // battery outline + terminal nub
            {
                g.DrawRectangle(p, 2f, 2f, 9f, 5f);
                g.FillRectangle(b, 11.3f, 3f, 1.6f, 3f);
            }
            else if (glyph == 2)       // sun: disc + rays
            {
                float cx = 5.8f, cy = 5.8f, r = 2.6f;
                g.FillEllipse(b, cx - r, cy - r, r * 2, r * 2);
                for (int k = 0; k < 8; k++)
                {
                    double a = k * Math.PI / 4;
                    g.DrawLine(p,
                        (float)(cx + Math.Cos(a) * 3.6), (float)(cy + Math.Sin(a) * 3.6),
                        (float)(cx + Math.Cos(a) * 5.3), (float)(cy + Math.Sin(a) * 5.3));
                }
            }
        }
    }

    static Icon MakeIcon(string text, Color bg, int glyph)
    {
        using (Bitmap bmp = new Bitmap(32, 32))
        using (Graphics g = Graphics.FromImage(bmp))
        using (Font f = new Font("Arial", text.Length > 2 ? 14 : 17, FontStyle.Bold, GraphicsUnit.Pixel))
        using (StringFormat sf = new StringFormat())
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(bg);
            DrawGlyph(g, glyph);
            sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
            g.DrawString(text, f, Brushes.White, new RectangleF(0, 4, 32, 28), sf);
            IntPtr h = bmp.GetHicon();
            Icon ic = (Icon)Icon.FromHandle(h).Clone();
            DestroyIcon(h);
            return ic;
        }
    }

    static NotifyIcon trayBat, trayLight;
    static Icon lastBatIcon, lastLightIcon;
    static MenuItem miBattery, miLight, miCharge, miEstimate, miStartup, miShowLight, miUpdate;
    static bool lowWarned = false;
    static bool showLight = true;

    static void ApplyShowLight()
    {
        if (trayLight != null) trayLight.Visible = showLight;
        if (miShowLight != null) miShowLight.Checked = showLight;
    }

    [STAThread]
    static void Main()
    {
        // Register to start with Windows automatically whenever run.
        SetAutostart(true);
        showLight = GetShowLightPref();

        trayBat = new NotifyIcon();
        trayBat.Visible = true;
        trayBat.Icon = MakeIcon("?", Color.Gray, 1);
        trayBat.Text = status;

        trayLight = new NotifyIcon();
        trayLight.Icon = MakeIcon("?", Color.Gray, 2);
        trayLight.Text = "Light: unknown";
        trayLight.Visible = showLight;

        ContextMenu menu = new ContextMenu();
        menu.MenuItems.Add(new MenuItem("K750 Solar v" + VERSION) { Enabled = false });
        menu.MenuItems.Add("-");
        miBattery = new MenuItem("Battery: ...") { Enabled = false };
        miLight = new MenuItem("Light: ...") { Enabled = false };
        miCharge = new MenuItem("Charging: ...") { Enabled = false };
        miEstimate = new MenuItem("") { Enabled = false, Visible = false };
        menu.MenuItems.Add(miBattery);
        menu.MenuItems.Add(miLight);
        menu.MenuItems.Add(miCharge);
        menu.MenuItems.Add(miEstimate);
        menu.MenuItems.Add("-");
        menu.MenuItems.Add("Check light now", delegate(object s, EventArgs e) { pollNow = true; });
        menu.MenuItems.Add("Log light data (15 s)", delegate(object s, EventArgs e)
        {
            try
            {
                debugFile = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "k750_debug.log");
                File.WriteAllText(debugFile, "");
                debugLog = true;
                pollNow = true;
                trayBat.BalloonTipTitle = "K750 light log";
                trayBat.BalloonTipText = "Logging 15 s. Put the keyboard in bright light and press its sun key now.";
                trayBat.ShowBalloonTip(5000);
                System.Windows.Forms.Timer stop = new System.Windows.Forms.Timer();
                stop.Interval = 15000;
                stop.Tick += delegate
                {
                    stop.Stop(); stop.Dispose(); debugLog = false;
                    trayBat.BalloonTipTitle = "K750 light log done";
                    trayBat.BalloonTipText = "Saved to Desktop\\k750_debug.log";
                    trayBat.ShowBalloonTip(6000);
                };
                stop.Start();
            }
            catch (Exception ex)
            {
                trayBat.BalloonTipTitle = "K750 light log";
                trayBat.BalloonTipText = "Log error: " + ex.Message;
                trayBat.ShowBalloonTip(5000);
            }
        });
        menu.MenuItems.Add("Save diagnostics report", delegate(object s, EventArgs e) { SaveDiagnostics(); });
        miUpdate = new MenuItem("Check for updates", delegate(object s, EventArgs e)
        {
            if (updateVersion != null) { Thread th = new Thread(ApplyUpdate); th.IsBackground = true; th.Start(); }
            else { Thread th = new Thread(CheckUpdateOnce); th.IsBackground = true; th.Start(); }
        });
        menu.MenuItems.Add(miUpdate);
        menu.MenuItems.Add("-");
        miStartup = new MenuItem("Start with Windows", delegate(object s, EventArgs e)
        {
            bool on = !miStartup.Checked;
            SetAutostart(on);
            miStartup.Checked = on;
        });
        miStartup.Checked = IsAutostart();
        menu.MenuItems.Add(miStartup);
        miShowLight = new MenuItem("Show light icon", delegate(object s, EventArgs e)
        {
            showLight = !showLight;
            SetShowLightPref(showLight);
            ApplyShowLight();
        });
        miShowLight.Checked = showLight;
        menu.MenuItems.Add(miShowLight);
        // Windows has no API to force a tray icon to stay out of the overflow;
        // it is a per-user Taskbar setting. This opens that settings page so
        // the user can switch the icons to "always show" in one place.
        menu.MenuItems.Add("Keep icons visible (Windows settings)\u2026", delegate(object s, EventArgs e)
        {
            try { System.Diagnostics.Process.Start("ms-settings:taskbar"); } catch { }
        });
        menu.MenuItems.Add("Quit", delegate(object s, EventArgs e)
        {
            run = false;
            trayBat.Visible = false;
            if (trayLight != null) trayLight.Visible = false;
            Application.Exit();
        });
        trayBat.ContextMenu = menu;
        trayLight.ContextMenu = menu;

        System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
        t.Interval = 1000;
        int shownBat = -2, shownLux = -2, shownState = -2;
        t.Tick += delegate
        {
            int b = battery;
            int lx = lux;
            int st = ChargeState();
            UpdateEstimate();

            // Battery icon: redraw only when the number changes.
            if (b != shownBat)
            {
                shownBat = b;
                Icon old = lastBatIcon;
                lastBatIcon = (b < 0) ? MakeIcon("?", Color.Gray, 1) : MakeIcon(b.ToString(), BatteryColor(b), 1);
                trayBat.Icon = lastBatIcon;
                if (old != null) old.Dispose();
            }

            // Light icon: redraw when the lux text or the colour-state changes.
            if (lx != shownLux || st != shownState)
            {
                shownLux = lx; shownState = st;
                Icon old = lastLightIcon;
                lastLightIcon = (lx < 0) ? MakeIcon("?", Color.Gray, 2) : MakeIcon(LuxText(lx), LightColor(), 2);
                trayLight.Icon = lastLightIcon;
                if (old != null) old.Dispose();
            }

            string stateWord = st == 2 ? "charging" : st == 1 ? "holding" : st == 0 ? "draining" : "unknown";

            string bt = b < 0 ? status : "K750 " + b + "% \u00b7 " + stateWord
                + (st == 0 && estText != null ? " \u00b7 " + estText : "");
            trayBat.Text = bt.Length > 63 ? bt.Substring(0, 63) : bt;

            string ltt = lx < 0 ? "Light: unknown" : "Light: " + lx + " lux (" + stateWord + ")";
            trayLight.Text = ltt.Length > 63 ? ltt.Substring(0, 63) : ltt;

            miBattery.Text = b < 0 ? status : "Battery: " + b + "%";
            miLight.Text = lx < 0 ? "Light: unknown" : "Light: " + lx + " lux";
            miCharge.Text = st == 2 ? "Enough light \u2013 charging"
                : st == 1 ? "Holding \u2013 light keeps it idle"
                : st == 0 ? "Too dim \u2013 draining"
                : "Charging: unknown";
            if (st == 0 && estText != null) { miEstimate.Text = "Battery: " + estText; miEstimate.Visible = true; }
            else miEstimate.Visible = false;
            miUpdate.Text = updateVersion != null ? "Update to " + updateVersion : "Check for updates";

            // Low-battery warning, once per drain (hysteresis).
            if (b >= 0 && b <= LOW_BATTERY && !lowWarned)
            {
                lowWarned = true;
                trayBat.BalloonTipTitle = "K750 battery low";
                trayBat.BalloonTipText = "Battery at " + b + "%." + (st == 2 ? "" : " Move it into brighter light.");
                trayBat.ShowBalloonTip(8000);
            }
            else if (b >= LOW_BATTERY_CLEAR)
            {
                lowWarned = false;
            }
        };
        t.Start();

        Thread w = new Thread(Worker); w.IsBackground = true; w.Start();
        Thread u = new Thread(UpdateChecker); u.IsBackground = true; u.Start();
        Application.Run();
        trayBat.Dispose();
        if (trayLight != null) trayLight.Dispose();
    }
}

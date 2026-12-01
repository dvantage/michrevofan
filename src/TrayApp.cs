using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MichrevoFan
{
    // Application shell: the main window, a tray icon with the CPU temperature that brings the window
    // back, settings-file watching, system events. Hardware work happens in FanController.
    sealed class TrayApp : ApplicationContext, IFanUi
    {
        readonly FanController ctl;
        readonly string configPath;
        readonly string title;
        readonly bool mock;
        readonly SynchronizationContext ui;
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu;
        readonly MainWindow window;
        readonly System.Windows.Forms.Timer reloadTimer;
        readonly List<EventWaitHandle> signals = new List<EventWaitHandle>();
        readonly List<RegisteredWaitHandle> waits = new List<RegisteredWaitHandle>();
        SettingsWindow settingsWindow;
        FileSystemWatcher watcher;
        ToolStripMenuItem infoItem;
        Icon currentIcon;
        string iconKey;
        FanStatus last;
        DateTime ignoreConfigUntil;
        int reloadAttempts;
        volatile bool exiting;

        public TrayApp(FanController controller, string config, string signalPrefix, bool mock, bool startMinimized)
        {
            ctl = controller;
            configPath = config;
            this.mock = mock;
            title = mock ? "MichrevoFan [симуляция]" : "MichrevoFan";
            ui = SynchronizationContext.Current;
            last = ctl.Snapshot();

            window = new MainWindow(this, ctl.CurrentSettings, last, mock);
            menu = BuildMenu();
            tray = new NotifyIcon();
            tray.ContextMenuStrip = menu;
            tray.Text = title;
            tray.MouseClick += OnTrayClick;
            UpdateIcon(-1, false);
            tray.Visible = true;

            reloadTimer = new System.Windows.Forms.Timer();
            reloadTimer.Interval = 700;
            reloadTimer.Tick += delegate { reloadTimer.Stop(); ReloadConfig(); };
            WatchConfig();

            ctl.StatusChanged += st => Post(() => OnStatus(st));
            ctl.Notify += (head, text, warn) => Post(() => Balloon(head, text, warn));
            ctl.CalibrationFinished += result => Post(() =>
            {
                SaveKey("calibration", result);
                window.SetCalibration(result);
            });
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionEnding += OnSessionEnding;

            Listen(signalPrefix + ".Quit", ExitApp);
            Listen(signalPrefix + ".Show", ShowWindow);

            if (!startMinimized) window.Show();
        }

        void Post(Action action)
        {
            if (exiting || ui == null) return;
            ui.Post(delegate { if (!exiting) action(); }, null);
        }

        // Named events let the installer, the Start-menu shortcut and a second copy talk to us.
        void Listen(string name, Action action)
        {
            try
            {
                var ev = new EventWaitHandle(false, EventResetMode.AutoReset, name);
                signals.Add(ev);
                waits.Add(ThreadPool.RegisterWaitForSingleObject(ev, delegate { Post(action); }, null, Timeout.Infinite, false));
            }
            catch (Exception ex)
            {
                Log.Warn("не удалось создать сигнал " + name + ": " + ex.Message);
            }
        }

        public void ShowWindow()
        {
            if (exiting) return;
            if (settingsWindow != null) settingsWindow.Activate();
            else window.ShowAndActivate();
        }

        // ---------------------------------------------------------------- tray

        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip();
            var open = new ToolStripMenuItem("Открыть MichrevoFan", null, delegate { ShowWindow(); });
            open.Font = new Font(open.Font, FontStyle.Bold);
            infoItem = new ToolStripMenuItem("…");
            infoItem.Enabled = false;
            m.Items.Add(open);
            m.Items.Add(infoItem);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Настройки", null, delegate { ShowSettings(); }));
            m.Items.Add(new ToolStripMenuItem("Выход", null, delegate { ExitApp(); }));
            m.Opening += delegate { infoItem.Text = StatusLine(last); };
            return m;
        }

        void OnTrayClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) ShowWindow();
        }

        void OnStatus(FanStatus s)
        {
            last = s;
            UpdateIcon(s.Error != null ? -1 : s.CpuTemp, s.Emergency);
            string tip = TooltipText(s);
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            window.UpdateStatus(s);
        }

        string TooltipText(FanStatus s)
        {
            if (s.Error != null) return title + "\nнет связи с BIOS";
            string temp = s.CpuTemp >= 0 ? s.CpuTemp + "°C" : "?";
            string rpm = s.Rpm >= 0 ? s.Rpm + " об/мин" : "?";
            return "CPU " + temp + " · " + rpm + "\n" + ModeText(s);
        }

        static string ModeText(FanStatus s)
        {
            if (s.Calibrating) return s.CalibrationText ?? "калибровка";
            if (s.Emergency) return "перегрев · 100 %";
            string duty = s.Duty >= 0 && s.Duty <= 100 ? s.Duty + " %" : "…";
            switch (s.Mode)
            {
                case FanMode.Auto: return "авто (EC)";
                case FanMode.Curve: return "по профилю · " + duty;
                default: return "постоянно · " + duty;
            }
        }

        static string StatusLine(FanStatus s)
        {
            if (s.Error != null) return "Нет связи с BIOS";
            return string.Format("CPU {0} · {1} · {2}",
                s.CpuTemp >= 0 ? s.CpuTemp + " °C" : "?",
                s.Rpm >= 0 ? s.Rpm + " об/мин" : "?",
                ModeText(s));
        }

        void Balloon(string head, string text, bool warning)
        {
            tray.ShowBalloonTip(warning ? 8000 : 4000, head, string.IsNullOrEmpty(text) ? " " : text,
                warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);

        static string IconText(int temp)
        {
            return temp < 0 ? "!" : temp > 99 ? "99" : temp.ToString(CultureInfo.InvariantCulture);
        }

        static Color IconColor(int temp, bool hot)
        {
            return temp < 0 ? Color.FromArgb(110, 110, 110)
                : hot || temp >= 80 ? Color.FromArgb(200, 40, 40)
                : temp >= 65 ? Color.FromArgb(215, 115, 0)
                : Color.FromArgb(40, 120, 60);
        }

        // Rounded square with the CPU temperature; colour by temperature, grey "!" when there is no data.
        internal static Bitmap RenderIcon(int temp, bool hot, int size)
        {
            string text = IconText(temp);
            var bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                using (GraphicsPath path = Theme.Round(new RectangleF(0, 0, size - 1, size - 1), Math.Max(2, size / 5)))
                using (var brush = new SolidBrush(IconColor(temp, hot)))
                    g.FillPath(brush, path);
                float px = text.Length > 1 ? size * 0.62f : size * 0.72f;
                using (var font = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var format = new StringFormat())
                {
                    format.Alignment = StringAlignment.Center;
                    format.LineAlignment = StringAlignment.Center;
                    g.DrawString(text, font, Brushes.White, new RectangleF(-2, 0, size + 4, size + 1), format);
                }
            }
            return bmp;
        }

        void UpdateIcon(int temp, bool hot)
        {
            string key = IconText(temp) + "|" + IconColor(temp, hot).ToArgb();
            if (key == iconKey) return;
            iconKey = key;
            Icon icon;
            using (Bitmap bmp = RenderIcon(temp, hot, Math.Max(16, SystemInformation.SmallIconSize.Width)))
            {
                IntPtr handle = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(handle))
                        icon = (Icon)tmp.Clone();
                }
                finally
                {
                    DestroyIcon(handle);
                }
            }
            tray.Icon = icon;
            if (currentIcon != null) currentIcon.Dispose();
            currentIcon = icon;
        }

        // ---------------------------------------------------------------- IFanUi (called by the window)

        public bool Exiting { get { return exiting; } }

        public void SelectMode(FanMode m, int value)
        {
            ctl.SetMode(m, value);
            SaveKey("mode", m.ToString().ToLowerInvariant());
            if (m == FanMode.Fixed) SaveKey("fixed", value.ToString(CultureInfo.InvariantCulture));
        }

        public void SelectPower(int pm)
        {
            ctl.SetPowerMode(pm);
            SaveKey("power_mode", pm == Hw.PowerSilence ? "silence" : pm == Hw.PowerBalance ? "balance" : "performance");
        }

        public void ToggleCalibration()
        {
            if (ctl.IsCalibrating)
            {
                ctl.CancelCalibration();
                return;
            }
            DialogResult answer = MessageBox.Show(window.Visible ? window : null,
                "Вентилятор по очереди пройдёт 100, 70, 50, 40, 30, 20 и 0 %. На каждой ступени программа ждёт, " +
                "пока обороты установятся, и запоминает их.\n\n" +
                "Это займёт 2–4 минуты. Если CPU нагреется до " + Calibration.AbortTemp + " °C, калибровка прервётся " +
                "и вентилятор вернётся в прежний режим.\n\nЛучше ничего не запускать на это время. Начать?",
                "Калибровка вентилятора", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (answer == DialogResult.OK) ctl.StartCalibration();
        }

        public bool ApplyCurveSettings(string curve, int minDuty, int hysteresis, int emergencyTemp, out Settings applied, out string error)
        {
            applied = null;
            error = null;
            try
            {
                ignoreConfigUntil = DateTime.UtcNow.AddSeconds(2);
                var keys = new List<KeyValuePair<string, string>>();
                keys.Add(new KeyValuePair<string, string>("curve", curve));
                keys.Add(new KeyValuePair<string, string>("min_duty", minDuty.ToString(CultureInfo.InvariantCulture)));
                keys.Add(new KeyValuePair<string, string>("hysteresis", hysteresis.ToString(CultureInfo.InvariantCulture)));
                keys.Add(new KeyValuePair<string, string>("emergency_temp", emergencyTemp.ToString(CultureInfo.InvariantCulture)));
                keys.Add(new KeyValuePair<string, string>("mode", "curve"));
                Settings.SetKeys(configPath, keys);
                applied = Settings.Load(configPath);
                ctl.UpdateSettings(applied);
                ctl.SetMode(FanMode.Curve, applied.FixedDuty);
                Log.Info(string.Format("профиль применён: {0}; минимум {1} %, гистерезис {2} °C, авария {3} °C",
                    applied.Curve, applied.MinDuty, applied.Hysteresis, applied.EmergencyTemp));
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("не удалось применить профиль", ex);
                error = ex.Message;
                return false;
            }
        }

        public void ShowSettings()
        {
            if (exiting) return;
            ShowWindow();
            if (settingsWindow != null) return;

            using (var dialog = new SettingsWindow(ctl.CurrentSettings, mock, SavePolling))
            {
                settingsWindow = dialog;
                try { dialog.ShowDialog(window); }
                finally { settingsWindow = null; }
            }
        }

        public void OpenLog() { OpenInNotepad(Log.FilePath); }

        void ExitApp()
        {
            if (exiting) return;
            exiting = true;
            Log.Info("выход по команде");
            tray.Visible = false;
            if (settingsWindow != null) settingsWindow.Close();
            window.Close();
            ctl.Shutdown();
            ExitThread();
        }

        // ---------------------------------------------------------------- settings file

        void SavePolling(int? pollMs, int? downPolls)
        {
            Settings current = Settings.Load(configPath);
            var keys = new List<KeyValuePair<string, string>>();
            if (pollMs.HasValue)
                keys.Add(new KeyValuePair<string, string>("poll_ms", pollMs.Value.ToString(CultureInfo.InvariantCulture)));
            if (downPolls.HasValue)
                keys.Add(new KeyValuePair<string, string>("down_polls", downPolls.Value.ToString(CultureInfo.InvariantCulture)));
            Settings.SetKeys(configPath, keys);
            ignoreConfigUntil = DateTime.UtcNow.AddSeconds(2);
            ctl.SetPolling(pollMs ?? current.PollMs, downPolls ?? current.DownPolls);
        }

        void WatchConfig()
        {
            try
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(configPath));
                watcher = new FileSystemWatcher(dir, Path.GetFileName(configPath));
                watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName;
                watcher.Changed += OnConfigEvent;
                watcher.Created += OnConfigEvent;
                watcher.Renamed += OnConfigEvent;
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                Log.Warn("не могу следить за " + configPath + ": " + ex.Message);
            }
        }

        void OnConfigEvent(object sender, FileSystemEventArgs e)
        {
            Post(delegate
            {
                reloadAttempts = 0;
                reloadTimer.Stop();
                reloadTimer.Start();
            });
        }

        void ReloadConfig()
        {
            if (DateTime.UtcNow < ignoreConfigUntil) return;   // our own write
            try
            {
                Settings s = Settings.Load(configPath);
                ctl.UpdateSettings(s);
                ctl.SetMode(s.Mode, s.FixedDuty);
                window.OnSettingsChangedOutside(s);
                Log.Info("настройки перечитаны");
                Balloon(title, "Настройки из fanctl.ini перечитаны", false);
            }
            catch (IOException ex)
            {
                if (++reloadAttempts < 4) reloadTimer.Start();   // the editor may still hold the file
                else Log.Error("не могу прочитать " + configPath, ex);
            }
            catch (Exception ex)
            {
                Log.Error("ошибка в " + configPath, ex);
                Balloon("Ошибка в fanctl.ini", ex.Message + "\nРаботаю со старыми настройками.", true);
            }
        }

        void SaveKey(string key, string value)
        {
            try
            {
                ignoreConfigUntil = DateTime.UtcNow.AddSeconds(2);
                Settings.SetKey(configPath, key, value);
            }
            catch (Exception ex)
            {
                Log.Error("не удалось сохранить " + key + " в " + configPath, ex);
            }
        }

        static void OpenInNotepad(string path)
        {
            try
            {
                var psi = new ProcessStartInfo("notepad.exe", "\"" + path + "\"");
                psi.UseShellExecute = false;
                using (Process.Start(psi)) { }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "MichrevoFan", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ---------------------------------------------------------------- system events

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend) ctl.OnSuspend();
            else if (e.Mode == PowerModes.Resume) ctl.OnResume();
        }

        void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            ctl.OnSessionEnding();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                exiting = true;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                SystemEvents.SessionEnding -= OnSessionEnding;
                foreach (RegisteredWaitHandle w in waits) w.Unregister(null);
                foreach (EventWaitHandle s in signals) s.Dispose();
                if (watcher != null) watcher.Dispose();
                reloadTimer.Dispose();
                tray.Visible = false;
                tray.Dispose();
                menu.Dispose();
                window.Dispose();
                if (currentIcon != null) currentIcon.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

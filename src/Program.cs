using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MichrevoFan
{
    static class Program
    {
        // Mutex name; the running copy also listens to "<prefix>.Quit" and "<prefix>.Show".
        const string Prefix = "Global\\MichrevoFanControl";
        const string MockPrefix = "Local\\MichrevoFanControl.Mock";

        static FanController controller;

        // fanctl.exe                     window + tray icon (needs admin); a second start brings the window up
        //   --minimized                  start with the window hidden (logon task)
        //   --config <file>              settings file (default %ProgramData%\MichrevoFan\fanctl.ini)
        //   --log <file>                 log file (default: next to the settings)
        //   --mock [--scenario basic|idle]   simulated EC instead of the BIOS (no admin needed)
        //   --headless --seconds N [--script "t=cmd;..."]   run without UI, for tests
        //   --quit                       ask the running copy to exit (it hands the fan to the EC)
        //   --set-auto                   hand the fan to the EC and exit
        //   --screenshot <file.png>      render the window with demo data and exit
        //   --selftest                   unit checks
        //   --ensure-startup-task        installer entry point; creates the logon task if absent
        //   --install-tasks              creates the logon and Start-menu tasks if absent
        //   --remove-tasks               removes both installed tasks
        [STAThread]
        static int Main(string[] args)
        {
            bool mock = Has(args, "--mock");
            bool headless = Has(args, "--headless");
            bool selftest = Has(args, "--selftest");
            bool startMinimized = Has(args, "--minimized");
            if (selftest || headless)
            {
                Log.Echo = true;
                try { Console.OutputEncoding = new UTF8Encoding(false); }
                catch { }
            }

            string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MichrevoFan");
            string config = Path.GetFullPath(Arg(args, "--config") ?? Path.Combine(dataDir, "fanctl.ini"));
            Log.Init(Arg(args, "--log") ?? Path.Combine(Path.GetDirectoryName(config), "fanctl.log"));

            string prefix = mock ? MockPrefix : Prefix;
            if (selftest) return SelfTest.Run();
            if (Has(args, "--ensure-startup-task")) return RunTaskCommand(mock, StartupTask.EnsureRegistered);
            if (Has(args, "--install-tasks")) return RunTaskCommand(mock, StartupTask.EnsureInstalledTasks);
            if (Has(args, "--remove-tasks")) return RunTaskCommand(mock, StartupTask.RemoveInstalledTasks);
            if (Has(args, "--quit")) return QuitRunning(prefix);
            if (Has(args, "--set-auto")) return SetAutoOnce();

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string shot = Arg(args, "--screenshot");
            if (shot != null) return Screenshot(shot);

            bool created;
            using (var single = new Mutex(true, prefix, out created))
            {
                if (!created)
                {
                    if (startMinimized) return 0;
                    if (Signal(prefix + ".Show", 15)) return 0;   // bring the running copy's window up
                    Message("MichrevoFan уже запущен.", headless, false);
                    return 2;
                }
                try
                {
                    return RunOwned(args, mock, headless, config, prefix, startMinimized);
                }
                finally
                {
                    if (controller != null) controller.Shutdown();
                    single.ReleaseMutex();
                }
            }
        }

        static int RunOwned(string[] args, bool mock, bool headless, string config, string prefix, bool startMinimized)
        {
            if (!mock && !IsAdmin())
            {
                Message("Нужны права администратора: WMI-интерфейс BIOS доступен только администраторам.", headless, true);
                return 3;
            }
            Settings settings = LoadSettings(config, headless);
            IFanHardware hw = mock ? (IFanHardware)SimulatedFanHardware.Create(Arg(args, "--scenario")) : new WmiFanHardware();
            controller = new FanController(hw, settings);
            AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            Log.Info(string.Format("запуск{0}: режим — {1}, настройки — {2}",
                mock ? " [симуляция]" : "", FanController.DescribeMode(settings.Mode, settings.FixedDuty), config));
            controller.Start();

            if (headless) return RunHeadless(args, hw);

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += OnThreadException;
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            using (var app = new TrayApp(controller, config, prefix, mock, startMinimized))
                Application.Run(app);
            return 0;
        }

        static Settings LoadSettings(string path, bool headless)
        {
            try
            {
                if (!File.Exists(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, Settings.DefaultIniText(), new UTF8Encoding(true));
                    Log.Info("создан файл настроек " + path);
                }
                return Settings.Load(path);
            }
            catch (Exception ex)
            {
                Log.Error("ошибка в настройках", ex);
                Message("Ошибка в " + path + ":\n" + ex.Message + "\n\nРаботаю с настройками по умолчанию.", headless, true);
                return new Settings();
            }
        }

        static bool Signal(string name, int attempts)
        {
            for (int i = 0; i < attempts; i++)
            {
                try
                {
                    using (EventWaitHandle ev = EventWaitHandle.OpenExisting(name))
                        ev.Set();
                    return true;
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    Thread.Sleep(200);   // the copy may still be starting
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            }
            return false;
        }

        static bool IsRunning(string prefix)
        {
            Mutex m;
            try
            {
                if (!Mutex.TryOpenExisting(prefix, out m)) return false;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            m.Dispose();
            return true;
        }

        static int QuitRunning(string prefix)
        {
            if (!IsRunning(prefix)) return 0;
            if (!Signal(prefix + ".Quit", 25))
            {
                Log.Error("--quit: не удалось подать сигнал выхода (нет прав или копия не отвечает)");
                return 5;
            }
            for (int i = 0; i < 50; i++)   // wait up to 10 s for the copy to exit
            {
                if (!IsRunning(prefix)) return 0;
                Thread.Sleep(200);
            }
            Log.Error("--quit: запущенная копия не завершилась за 10 с");
            return 1;
        }

        static int SetAutoOnce()
        {
            if (!IsAdmin()) return 3;
            try
            {
                using (var hw = new WmiFanHardware())
                {
                    hw.Connect();
                    hw.SetFanDuty(1, Hw.Auto);
                    hw.SetFanDuty(2, Hw.Auto);
                }
                Log.Info("--set-auto: вентилятор отдан EC");
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("--set-auto", ex);
                return 1;
            }
        }

        static int RunTaskCommand(bool mock, Action command)
        {
            if (mock || !IsAdmin()) return 3;
            try
            {
                command();
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("не удалось изменить задачи MichrevoFan в Планировщике", ex);
                return 1;
            }
        }

        static int Screenshot(string path)
        {
            var s = new Settings();
            var st = new FanStatus();
            st.CpuTemp = 63;
            st.Rpm = 2240;
            st.Duty = 44;
            st.Mode = FanMode.Curve;
            st.FixedDuty = 50;
            st.PowerMode = Hw.PowerBalance;
            using (var win = new MainWindow(new NullUi(), s, st, false))
            {
                win.StartPosition = FormStartPosition.Manual;
                win.Location = new Point(-10000, -10000);
                win.ShowInTaskbar = false;
                win.FillDemoHistory();
                win.Show();
                Application.DoEvents();
                win.UpdateStatus(st);
                Application.DoEvents();
                using (var bmp = new Bitmap(win.Width, win.Height))
                {
                    win.DrawToBitmap(bmp, new Rectangle(Point.Empty, win.Size));
                    bmp.Save(path, ImageFormat.Png);
                }
            }
            Log.Info("снимок окна: " + path);
            return 0;
        }

        // ---------------------------------------------------------------- headless run for tests

        static int RunHeadless(string[] args, IFanHardware hw)
        {
            double seconds = double.Parse(Arg(args, "--seconds") ?? "20", CultureInfo.InvariantCulture);
            controller.StatusChanged += st => Log.Info(string.Format("статус: CPU {0} °C, {1} об/мин, FAN1 {2}{3}{4}{5}",
                st.CpuTemp, st.Rpm,
                st.Duty == Hw.Auto ? "авто" : st.Duty < 0 ? "—" : st.Duty + " %",
                st.Emergency ? ", ПЕРЕГРЕВ" : "",
                st.Calibrating ? ", " + st.CalibrationText : "",
                st.Error != null ? ", ОШИБКА: " + st.Error : ""));
            controller.Notify += (head, text, warn) => Log.Info("уведомление: " + head + " — " + text);
            controller.CalibrationFinished += result => Log.Info("калибровка, результат: " + result);

            List<KeyValuePair<double, string>> script = ParseScript(Arg(args, "--script"));
            Stopwatch clock = Stopwatch.StartNew();
            int next = 0;
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                while (next < script.Count && clock.Elapsed.TotalSeconds >= script[next].Key)
                {
                    RunCommand(script[next].Value);
                    next++;
                }
                Thread.Sleep(50);
            }
            controller.Shutdown();

            var sim = hw as SimulatedFanHardware;
            if (sim == null) return 0;
            bool ok = !sim.ManualActive && sim.Fan1Register == 0x00;
            Log.Info(string.Format("после выхода FAN1 = 0x{0:X2}: {1}", sim.Fan1Register, ok ? "PASS, вентилятор у EC" : "FAIL"));
            return ok ? 0 : 1;
        }

        static List<KeyValuePair<double, string>> ParseScript(string script)
        {
            var list = new List<KeyValuePair<double, string>>();
            if (string.IsNullOrEmpty(script)) return list;
            foreach (string part in script.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                double at = double.Parse(part.Substring(0, eq).Trim(), CultureInfo.InvariantCulture);
                list.Add(new KeyValuePair<double, string>(at, part.Substring(eq + 1).Trim()));
            }
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            return list;
        }

        static void RunCommand(string command)
        {
            Log.Info("сценарий: " + command);
            string[] p = command.Split(':');
            switch (p[0])
            {
                case "auto": controller.SetMode(FanMode.Auto, 0); break;
                case "curve": controller.SetMode(FanMode.Curve, 0); break;
                case "fixed": controller.SetMode(FanMode.Fixed, int.Parse(p[1], CultureInfo.InvariantCulture)); break;
                case "power": controller.SetPowerMode(int.Parse(p[1], CultureInfo.InvariantCulture)); break;
                case "calibrate": controller.StartCalibration(); break;
                case "cancel": controller.CancelCalibration(); break;
                case "suspend": controller.OnSuspend(); break;
                case "resume": controller.OnResume(); break;
                case "logoff": controller.OnSessionEnding(); break;
                default: Log.Warn("неизвестная команда сценария: " + command); break;
            }
        }

        // ---------------------------------------------------------------- helpers

        static void OnUnhandled(object sender, UnhandledExceptionEventArgs e)
        {
            Log.Error("необработанное исключение: " + e.ExceptionObject);
            if (controller != null) controller.Shutdown();
        }

        static void OnProcessExit(object sender, EventArgs e)
        {
            if (controller != null) controller.Shutdown();
        }

        static void OnThreadException(object sender, ThreadExceptionEventArgs e)
        {
            Log.Error("исключение в интерфейсе", e.Exception);
        }

        static bool IsAdmin()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        static void Message(string text, bool console, bool error)
        {
            if (console)
            {
                if (error) Log.Error(text);
                else Log.Info(text);
                return;
            }
            MessageBox.Show(text, "MichrevoFan", MessageBoxButtons.OK, error ? MessageBoxIcon.Error : MessageBoxIcon.Information);
        }

        static bool Has(string[] args, string name)
        {
            foreach (string a in args)
                if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string Arg(string[] args, string name)
        {
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }
    }
}

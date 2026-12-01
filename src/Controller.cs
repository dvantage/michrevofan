using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace MichrevoFan
{
    sealed class FanStatus
    {
        public int CpuTemp = -1;
        public int Rpm = -1;
        public int Rpm2 = -1;
        public int Duty = -1;            // last value written to FAN1: 0..100 %, Hw.Auto, -1 = nothing yet
        public FanMode Mode;
        public int FixedDuty;
        public int PowerMode = -1;
        public bool Emergency;
        public bool Calibrating;
        public string CalibrationText;
        public string Error;             // null while the BIOS answers
        public bool ForeignControl;      // someone else put a manual duty into FAN1 while we are in Auto
        public bool ControlCenterRunning;

        public FanStatus Clone() { return (FanStatus)MemberwiseClone(); }
    }

    // Temperature -> duty with hysteresis: speeds up at once, slows down only when the curve,
    // evaluated `hysteresis` degrees higher, stays below the current duty for `downPolls` polls.
    sealed class CurveRegulator
    {
        int current = -1;
        int downCount;

        public int Next(FanCurve curve, int temp, int minDuty, int hysteresis, int downPolls)
        {
            int up = Clamp(curve.Eval(temp), minDuty);
            if (current < 0 || up >= current)
            {
                current = up;
                downCount = 0;
                return current;
            }
            int down = Clamp(curve.Eval(temp + hysteresis), minDuty);
            if (down < current)
            {
                downCount++;
                if (downCount >= downPolls)
                {
                    current = down;
                    downCount = 0;
                }
            }
            else downCount = 0;
            return current;
        }

        public void Reset()
        {
            current = -1;
            downCount = 0;
        }

        static int Clamp(int duty, int minDuty) { return Math.Max(minDuty, Math.Min(100, duty)); }
    }

    // Steps the fan through fixed duties and records the RPM where it settles.
    sealed class Calibration
    {
        public static readonly int[] Steps = { 100, 70, 50, 40, 30, 20, 0 };
        public const int AbortTemp = 80;
        const int MinStepSeconds = 8;
        const int MaxStepSeconds = 75;
        const int StableRpm = 25;

        public Func<DateTime> Clock = () => DateTime.UtcNow;
        readonly List<int> rpms = new List<int>();
        readonly List<string> results = new List<string>();
        int index;
        DateTime stepStart;
        bool started;

        public Calibration() { Text = "калибровка: старт"; }

        public bool Done { get; private set; }
        public bool Aborted { get; private set; }
        public string Text { get; private set; }
        public string ResultString { get { return string.Join(", ", results.ToArray()); } }

        // Called about once a second; returns the duty to apply now.
        public int Update(int temp, int rpm)
        {
            DateTime now = Clock();
            if (!started)
            {
                started = true;
                stepStart = now;
            }
            if (Done) return Steps[Math.Min(index, Steps.Length - 1)];
            if (temp >= AbortTemp)
            {
                Done = true;
                Aborted = true;
                Text = "калибровка прервана: CPU " + temp + " °C";
                return Steps[Math.Min(index, Steps.Length - 1)];
            }
            rpms.Add(rpm);
            int n = rpms.Count;
            double secs = (now - stepStart).TotalSeconds;
            bool stable = secs >= MinStepSeconds && n >= 7
                && Math.Abs(rpms[n - 1] - rpms[n - 4]) <= StableRpm
                && Math.Abs(rpms[n - 4] - rpms[n - 7]) <= StableRpm;
            bool stopped = n >= 3 && rpms[n - 1] == 0 && rpms[n - 2] == 0 && rpms[n - 3] == 0;
            if (stable || stopped || secs >= MaxStepSeconds)
            {
                int k = Math.Min(3, n), sum = 0;
                for (int i = n - k; i < n; i++) sum += rpms[i];
                results.Add(Steps[index] + ":" + (sum / k) + (stable || stopped ? "" : "~"));
                index++;
                rpms.Clear();
                stepStart = now;
                if (index >= Steps.Length)
                {
                    Done = true;
                    Text = "калибровка завершена";
                    return Steps[Steps.Length - 1];
                }
            }
            Text = string.Format("калибровка {0}/{1}: {2} %, {3} об/мин", index + 1, Steps.Length, Steps[index], rpm);
            return Steps[index];
        }
    }

    // Owns the hardware: a background thread polls the sensors, decides the duty and writes it.
    // Every way out (menu, logoff, sleep, crash handlers, lost BIOS) hands the fan back to the EC.
    sealed class FanController
    {
        readonly IFanHardware hw;
        readonly object hwLock = new object();      // serializes every hardware call
        readonly object stateLock = new object();   // guards the fields shared with the UI
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly CurveRegulator regulator = new CurveRegulator();
        readonly FanStatus status = new FanStatus();
        Thread worker;
        volatile bool stopRequested;
        volatile bool shuttingDown;
        volatile bool suspended;
        int shutdownStarted;
        long holdAutoUntil;                         // DateTime ticks (UTC): keep the EC in charge until then

        // shared with the UI (stateLock)
        Settings settings;
        FanMode mode;
        int fixedDuty;
        int pendingPowerMode;
        bool resetRegulator;
        Calibration calibration;
        bool calibrationCancel;

        // hardware bookkeeping (hwLock)
        int lastWritten = -1;
        int fanCount = 1;

        // worker thread only
        int failures;
        DateTime nextConnect = DateTime.MinValue;
        bool emergency;
        int badTemp;
        int lastTarget = -1;
        bool lostNotified;
        bool foreignNotified;
        bool controlCenterRunning;
        int ticks;

        public event Action<FanStatus> StatusChanged;
        public event Action<string, string, bool> Notify;   // title, text, warning
        public event Action<string> CalibrationFinished;     // "duty:rpm, ..." on success

        public FanController(IFanHardware hardware, Settings s)
        {
            hw = hardware;
            settings = s.Clone();
            mode = s.Mode;
            fixedDuty = s.FixedDuty;
            pendingPowerMode = PowerModeFromName(s.PowerMode);
            status.Mode = mode;
            status.FixedDuty = fixedDuty;
        }

        // ---------------------------------------------------------------- called from the UI

        public void Start()
        {
            worker = new Thread(Run);
            worker.IsBackground = true;
            worker.Name = "FanController";
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        public void SetMode(FanMode m, int fixedValue)
        {
            lock (stateLock)
            {
                if (calibration != null) calibrationCancel = true;
                mode = m;
                if (m == FanMode.Fixed) fixedDuty = fixedValue;
                resetRegulator = true;
                status.Mode = m;
                status.FixedDuty = fixedDuty;
            }
            Log.Info("режим: " + DescribeMode(m, fixedValue));
            wake.Set();
        }

        public void SetPowerMode(int pm)
        {
            lock (stateLock) pendingPowerMode = pm;
            wake.Set();
        }

        public void UpdateSettings(Settings s)
        {
            lock (stateLock)
            {
                settings = s.Clone();
                resetRegulator = true;
            }
            wake.Set();
        }

        public void SetPolling(int pollMs, int downPolls)
        {
            lock (stateLock)
            {
                Settings updated = settings.Clone();
                updated.PollMs = pollMs;
                updated.DownPolls = downPolls;
                settings = updated;
            }
            wake.Set();
        }

        public void StartCalibration()
        {
            lock (stateLock)
            {
                if (calibration != null) return;
                calibration = new Calibration();
                calibrationCancel = false;
            }
            Log.Info("калибровка: старт");
            wake.Set();
        }

        public void CancelCalibration()
        {
            lock (stateLock)
            {
                if (calibration != null) calibrationCancel = true;
            }
            wake.Set();
        }

        public bool IsCalibrating { get { lock (stateLock) return calibration != null; } }

        public FanStatus Snapshot() { lock (stateLock) return status.Clone(); }

        public Settings CurrentSettings { get { lock (stateLock) return settings.Clone(); } }

        public void OnSuspend()
        {
            suspended = true;
            CancelCalibration();
            Log.Info("уход в сон: отдаю вентилятор EC");
            WriteAutoBestEffort();
        }

        public void OnResume()
        {
            Log.Info("пробуждение: восстанавливаю режим");
            lock (hwLock) lastWritten = -1;
            lock (stateLock) resetRegulator = true;
            suspended = false;
            wake.Set();
        }

        // Logoff or shutdown: give the fan to the EC and do not take it back for a while
        // (if the session does not end after all, control resumes by itself).
        public void OnSessionEnding()
        {
            Interlocked.Exchange(ref holdAutoUntil, DateTime.UtcNow.AddSeconds(60).Ticks);
            CancelCalibration();
            Log.Info("завершение сеанса: отдаю вентилятор EC");
            WriteAutoBestEffort();
        }

        // Stops the worker and hands the fan back to the EC. Safe from any thread, idempotent.
        public void Shutdown()
        {
            if (Interlocked.Exchange(ref shutdownStarted, 1) == 1) return;
            shuttingDown = true;
            stopRequested = true;
            wake.Set();
            if (worker != null && worker != Thread.CurrentThread) worker.Join(3000);
            WriteAutoBestEffort();
        }

        public void WriteAutoBestEffort()
        {
            lock (hwLock)
            {
                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    try
                    {
                        if (attempt > 1 || !hw.IsConnected) hw.Connect();
                        hw.SetFanDuty(1, Hw.Auto);
                        if (fanCount > 1) hw.SetFanDuty(2, Hw.Auto);
                        lastWritten = Hw.Auto;
                        Log.Info("вентилятор отдан EC (авто)");
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Error("не удалось отдать вентилятор EC, попытка " + attempt, ex);
                    }
                }
            }
        }

        // ---------------------------------------------------------------- worker thread

        void Run()
        {
            Log.Info("поток управления запущен");
            while (!stopRequested)
            {
                try { Tick(); }
                catch (Exception ex) { Log.Error("сбой в цикле управления", ex); }
                int wait;
                lock (stateLock) wait = calibration != null ? 1000 : settings.PollMs;
                wake.WaitOne(wait);
            }
            Log.Info("поток управления остановлен");
        }

        void Tick()
        {
            if (suspended || shuttingDown) return;
            if (DateTime.UtcNow.Ticks < Interlocked.Read(ref holdAutoUntil)) return;
            ticks++;

            Settings s;
            FanMode m;
            int fixedValue, pm;
            Calibration cal;
            bool cancelCal, reset;
            lock (stateLock)
            {
                s = settings;
                m = mode;
                fixedValue = fixedDuty;
                pm = pendingPowerMode;
                pendingPowerMode = -1;
                cal = calibration;
                cancelCal = calibrationCancel;
                reset = resetRegulator;
                resetRegulator = false;
            }
            if (reset) regulator.Reset();

            // 1. read the sensors
            int temp = -1, rpm1 = -1, rpm2 = -1, power = -1;
            Exception error = null;
            lock (hwLock)
            {
                try
                {
                    if (!hw.IsConnected)
                    {
                        if (DateTime.UtcNow < nextConnect)
                        {
                            if (pm >= 0) lock (stateLock) if (pendingPowerMode < 0) pendingPowerMode = pm;
                            return;
                        }
                        hw.Connect();
                        fanCount = hw.GetFanCount();
                        lastWritten = -1;
                        Log.Info("подключено к WMI BIOS, вентиляторов: " + fanCount);
                    }
                    if (pm >= 0)
                    {
                        hw.SetPowerMode(pm);
                        Log.Info("режим питания: " + PowerName(pm));
                        pm = -1;
                    }
                    temp = hw.ReadCpuTemp();
                    hw.ReadFanRpm(out rpm1, out rpm2);
                    power = hw.GetPowerMode();
                }
                catch (Exception ex) { error = ex; }
            }
            if (error != null)
            {
                if (pm >= 0) lock (stateLock) if (pendingPowerMode < 0) pendingPowerMode = pm;
                Failure(error);
                return;
            }
            if (failures > 0)
            {
                Log.Info("связь с BIOS восстановлена после ошибок: " + failures);
                if (lostNotified) RaiseNotify("Связь с BIOS восстановлена", "Управление вентилятором снова работает.", false);
                failures = 0;
                lostNotified = false;
            }

            // 2. decide
            bool tempOk = temp > 0 && temp < 125;
            badTemp = tempOk ? 0 : badTemp + 1;
            if (badTemp == 1) Log.Warn("неправдоподобная температура CPU: " + temp);

            if (cal != null && (cancelCal || !tempOk))
            {
                EndCalibration(cal, cancelCal ? "калибровка отменена" : "калибровка прервана: не читается температура");
                cal = null;
            }
            int target;
            if (cal != null)
            {
                target = cal.Update(temp, rpm1);
                if (cal.Done)
                {
                    EndCalibration(cal, cal.Aborted ? cal.Text : null);
                    cal = null;
                    target = Decide(m, fixedValue, s, temp, tempOk);
                }
            }
            else target = Decide(m, fixedValue, s, temp, tempOk);
            lastTarget = target;

            // 3. write, and re-send if the EC lost our command (sleep, EC reset, another program)
            int written = -1, reg = -1;
            bool wroteNow = false;
            lock (hwLock)
            {
                if (shuttingDown || suspended) return;
                if (DateTime.UtcNow.Ticks < Interlocked.Read(ref holdAutoUntil)) return;
                try
                {
                    reg = hw.ReadEcByte(Hw.RegFan1);
                    bool lost = target != Hw.Auto && lastWritten == target && reg >= 0 && reg != (0x80 | target);
                    if (lost) Log.Warn(string.Format("в FAN1 0x{0:X2} вместо 0x{1:X2}: повторяю команду", reg, 0x80 | target));
                    if (lost || NeedWrite(target, s.MinDuty))
                    {
                        hw.SetFanDuty(1, target);
                        if (fanCount > 1) hw.SetFanDuty(2, target);
                        lastWritten = target;
                        wroteNow = true;
                        Log.Info(string.Format("вентилятор: {0} (CPU {1} °C, {2} об/мин)",
                            target == Hw.Auto ? "авто" : target + " %", temp, rpm1));
                    }
                    written = lastWritten;
                }
                catch (Exception ex) { error = ex; }
            }
            if (error != null)
            {
                Failure(error);
                return;
            }

            bool foreign = !wroteNow && written == Hw.Auto && reg >= 0 && (reg & 0x80) != 0 && reg != (0x80 | Hw.Auto);
            if (foreign && !foreignNotified)
            {
                Log.Warn(string.Format("в FAN1 0x{0:X2}: вентилятором управляет другая программа", reg));
                RaiseNotify("Вентилятором управляет другая программа",
                    "В регистре EC ручная мощность, записанная не нами. Скорее всего, это ControlCenter.", true);
            }
            foreignNotified = foreign;

            if (ticks % 15 == 1)
            {
                bool running = IsRunning("ControlCenter");
                if (running && !controlCenterRunning)
                {
                    Log.Warn("запущен ControlCenter");
                    RaiseNotify("Запущен ControlCenter", "Он пишет в те же регистры EC и будет перебивать команды. Закройте его.", true);
                }
                controlCenterRunning = running;
            }

            lock (stateLock)
            {
                status.CpuTemp = temp;
                status.Rpm = rpm1;
                status.Rpm2 = rpm2;
                status.Duty = written;
                status.PowerMode = power;
                status.Emergency = emergency;
                status.Calibrating = calibration != null;
                status.CalibrationText = cal != null ? cal.Text : null;
                status.Error = null;
                status.ForeignControl = foreign;
                status.ControlCenterRunning = controlCenterRunning;
            }
            RaiseStatus();
        }

        int Decide(FanMode m, int fixedValue, Settings s, int temp, bool tempOk)
        {
            if (m == FanMode.Auto)
            {
                SetEmergency(false, temp);
                return Hw.Auto;
            }
            if (!tempOk)
            {
                // without a temperature the EC is the safer pilot
                if (badTemp >= 3) return Hw.Auto;
                return lastTarget >= 0 ? lastTarget : Hw.Auto;
            }
            if (temp >= s.EmergencyTemp) SetEmergency(true, temp);
            else if (temp <= s.EmergencyTemp - 5) SetEmergency(false, temp);
            if (emergency) return 100;
            if (m == FanMode.Fixed) return Math.Max(s.MinDuty, Math.Min(100, fixedValue));
            return regulator.Next(s.Curve, temp, s.MinDuty, s.Hysteresis, s.DownPolls);
        }

        bool NeedWrite(int target, int minDuty)
        {
            if (lastWritten == target) return false;
            if (lastWritten < 0 || lastWritten == Hw.Auto || target == Hw.Auto) return true;
            if (target >= 100 || target <= minDuty) return true;
            return Math.Abs(target - lastWritten) >= 2;
        }

        void SetEmergency(bool on, int temp)
        {
            if (on == emergency) return;
            emergency = on;
            if (on)
            {
                Log.Warn("перегрев: CPU " + temp + " °C, вентилятор на 100 %");
                RaiseNotify("Перегрев", "CPU " + temp + " °C — вентилятор на 100 %", true);
            }
            else Log.Info("перегрев прошёл: CPU " + temp + " °C");
        }

        void Failure(Exception ex)
        {
            failures++;
            if (failures == 1 || failures % 50 == 0) Log.Error("ошибка WMI (подряд: " + failures + ")", ex);
            if (failures >= 3)
            {
                lock (hwLock)
                {
                    try { hw.Dispose(); }
                    catch { }
                }
                nextConnect = DateTime.UtcNow.AddSeconds(2);
            }
            if (failures >= 5 && !lostNotified)
            {
                lostNotified = true;
                Log.Error("нет связи с BIOS: пробую отдать вентилятор EC");
                RaiseNotify("Нет связи с BIOS", "Не могу управлять вентилятором. Пробую отдать его EC и переподключиться.", true);
                WriteAutoBestEffort();
            }
            lock (stateLock) status.Error = "нет связи с BIOS: " + ex.Message;
            RaiseStatus();
        }

        void EndCalibration(Calibration cal, string abortReason)
        {
            lock (stateLock)
            {
                if (calibration == cal) calibration = null;
                calibrationCancel = false;
            }
            regulator.Reset();
            string result = cal.ResultString;
            if (abortReason != null)
            {
                Log.Warn(abortReason + (result.Length > 0 ? "; замеры: " + result : ""));
                RaiseNotify("Калибровка", abortReason, true);
                return;
            }
            Log.Info("калибровка завершена: " + result);
            RaiseNotify("Калибровка завершена", result, false);
            Action<string> h = CalibrationFinished;
            if (h != null) h(result);
        }

        static bool IsRunning(string processName)
        {
            Process[] list = Process.GetProcessesByName(processName);
            foreach (Process p in list) p.Dispose();
            return list.Length > 0;
        }

        void RaiseStatus()
        {
            Action<FanStatus> h = StatusChanged;
            if (h != null) h(Snapshot());
        }

        void RaiseNotify(string title, string text, bool warning)
        {
            Action<string, string, bool> h = Notify;
            if (h != null) h(title, text, warning);
        }

        // ---------------------------------------------------------------- names

        public static int PowerModeFromName(string name)
        {
            switch ((name ?? "").ToLowerInvariant())
            {
                case "silence": return Hw.PowerSilence;
                case "balance": return Hw.PowerBalance;
                case "performance": return Hw.PowerPerformance;
                default: return -1;
            }
        }

        public static string PowerName(int pm)
        {
            switch (pm)
            {
                case Hw.PowerSilence: return "тихий, 35 Вт";
                case Hw.PowerBalance: return "баланс, 45 Вт";
                case Hw.PowerPerformance: return "максимум, 65 Вт";
                default: return "неизвестно";
            }
        }

        public static string DescribeMode(FanMode m, int fixedValue)
        {
            switch (m)
            {
                case FanMode.Auto: return "авто (EC)";
                case FanMode.Curve: return "по профилю";
                default: return "постоянно " + fixedValue + " %";
            }
        }
    }
}

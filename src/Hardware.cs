using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;

namespace MichrevoFan
{
    static class Hw
    {
        public const int Auto = 101;          // FanDuty value that hands the fan back to the EC curve
        public const int RegFan1 = 0x33;      // EC RAM: FAN1 command, 0x80 | duty while manual
        public const int RegFan2 = 0x34;
        public const int PowerBalance = 0;
        public const int PowerPerformance = 1;
        public const int PowerSilence = 2;
    }

    interface IFanHardware : IDisposable
    {
        bool IsConnected { get; }
        void Connect();
        int ReadCpuTemp();
        void ReadFanRpm(out int fan1, out int fan2);
        void SetFanDuty(int fan, int duty);   // 0..100 %, Hw.Auto = EC curve
        int ReadEcByte(int offset);            // ACPI RAM of the EC (group 4); -1 if unavailable
        int GetPowerMode();
        void SetPowerMode(int mode);
        int GetFanCount();
    }

    // BIOS WMI interface of the MECHREVO iMini (see docs/protocol.md).
    sealed class WmiFanHardware : IFanHardware
    {
        ManagementScope scope;
        ManagementObject power;   // root\WMI PowerSwitchInterface
        ManagementObject ec;      // root\WMI SuRwECRegInterface (optional)

        public bool IsConnected { get { return power != null; } }

        public void Connect()
        {
            Dispose();
            var sc = new ManagementScope(@"\\.\root\WMI");
            sc.Connect();
            scope = sc;
            power = FirstInstance("PowerSwitchInterface");
            if (power == null) throw new InvalidOperationException("в root\\WMI нет экземпляра PowerSwitchInterface");
            try { ec = FirstInstance("SuRwECRegInterface"); }
            catch (Exception ex)
            {
                ec = null;
                Log.Warn("SuRwECRegInterface недоступен, проверки регистра FAN1 не будет: " + ex.Message);
            }
        }

        ManagementObject FirstInstance(string className)
        {
            using (var cls = new ManagementClass(scope, new ManagementPath(className), null))
            using (ManagementObjectCollection all = cls.GetInstances())
            {
                foreach (ManagementObject o in all) return o;
            }
            return null;
        }

        static ManagementBaseObject Invoke(ManagementObject target, string method, params object[] args)
        {
            if (target == null) throw new InvalidOperationException("нет подключения к WMI");
            ManagementBaseObject input = target.GetMethodParameters(method);
            try
            {
                for (int i = 0; i + 1 < args.Length; i += 2) input[(string)args[i]] = args[i + 1];
                return target.InvokeMethod(method, input, null);
            }
            finally
            {
                if (input != null) input.Dispose();
            }
        }

        public int ReadCpuTemp()
        {
            using (ManagementBaseObject o = Invoke(power, "GetHwTemp", "HwTempType", (byte)1))
                return (int)(Convert.ToInt64(o["Temp"]) & 0xFF);
        }

        public void ReadFanRpm(out int fan1, out int fan2)
        {
            using (ManagementBaseObject o = Invoke(power, "GetFanControl", "FanNumber", (byte)1))
            {
                long v = Convert.ToInt64(o["FanDuty"]);   // despite the name: RPM, fan1 in the low word
                fan1 = (int)(v & 0xFFFF);
                fan2 = (int)((v >> 16) & 0xFFFF);
            }
        }

        public void SetFanDuty(int fan, int duty)
        {
            if (fan < 1 || fan > 2) throw new ArgumentOutOfRangeException("fan");
            if (duty < 0 || duty > Hw.Auto) throw new ArgumentOutOfRangeException("duty");
            using (ManagementBaseObject o = Invoke(power, "SetFanControl", "FanNumber", (byte)fan, "FanDuty", (byte)duty))
            {
                int st = Convert.ToInt32(o["ResultStatus"]);
                if (st != 0) throw new InvalidOperationException("SetFanControl вернул " + st);
            }
        }

        public int ReadEcByte(int offset)
        {
            if (ec == null) return -1;
            uint groupOffset = (uint)(4 | ((offset & 0xFF) << 8));
            using (ManagementBaseObject o = Invoke(ec, "ReadECReg", "GroupOffset", groupOffset))
            {
                byte[] b = ParseHexList(o["uStringReturn"] as string);
                if (b.Length < 2 || b[0] != 0) return -1;
                return b[1];
            }
        }

        public int GetPowerMode()
        {
            using (ManagementBaseObject o = Invoke(power, "GetPowerMode"))
                return Convert.ToInt32(o["CurrentPowerMode"]);
        }

        public void SetPowerMode(int mode)
        {
            using (ManagementBaseObject o = Invoke(power, "SetPowerMode", "PowerMode", (byte)mode))
            {
                int st = Convert.ToInt32(o["ResultStatus"]);
                if (st != 0) throw new InvalidOperationException("SetPowerMode вернул " + st);
            }
        }

        public int GetFanCount()
        {
            using (ManagementBaseObject o = Invoke(power, "GetFeatureValue",
                "Reserved1", (byte)3, "Reserved2", (byte)0, "Reserved3", (byte)0, "Reserved4", (byte)0))
            {
                return Convert.ToInt32(o["ResultStatus"]) == 2 ? 2 : 1;
            }
        }

        // ReadECReg answers with ToHexString(Buffer): "0x00,0x01,0x00,..." = status, value, ...
        public static byte[] ParseHexList(string text)
        {
            var list = new List<byte>();
            if (string.IsNullOrEmpty(text)) return list.ToArray();
            foreach (string part in text.Split(new[] { ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = part.Trim().TrimEnd('\0');
                if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t.Substring(2);
                byte v;
                if (t.Length == 0 || !byte.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v))
                    return new byte[0];
                list.Add(v);
            }
            return list.ToArray();
        }

        public void Dispose()
        {
            if (power != null) { power.Dispose(); power = null; }
            if (ec != null) { ec.Dispose(); ec = null; }
            scope = null;
        }
    }

    // In-memory model of the iMini EC for tests: ramps like the real one (about +2 %/s, -1 %/s).
    sealed class SimulatedFanHardware : IFanHardware
    {
        readonly object sync = new object();
        readonly DateTime start = DateTime.UtcNow;
        DateTime last = DateTime.UtcNow;
        double pwm = 35;
        int fan1Reg, fan2Reg;
        bool manual;
        int manualDuty;
        int powerMode = Hw.PowerPerformance;
        bool connected;

        public Func<double, int> TempAt = t => 50;   // seconds since start -> CPU temperature
        public double ResetAt = -1;                   // EC drops the manual setting (as after sleep)
        public double FailFrom = -1, FailTo = -1;     // WMI unavailable in this window

        public static SimulatedFanHardware Create(string scenario)
        {
            var sim = new SimulatedFanHardware();
            switch ((scenario ?? "basic").ToLowerInvariant())
            {
                case "idle":
                    sim.TempAt = t => 47;
                    break;
                default:
                    // idle -> load -> overheat -> cool down; EC drops FAN1 at 20 s; WMI is down 26..33 s
                    sim.TempAt = t => t < 6 ? 48 : t < 12 ? 75 : t < 16 ? 92 : t < 24 ? 70 : 50;
                    sim.ResetAt = 20;
                    sim.FailFrom = 26;
                    sim.FailTo = 33;
                    break;
            }
            return sim;
        }

        public bool IsConnected { get { lock (sync) return connected; } }
        public bool ManualActive { get { lock (sync) return manual; } }
        public int Fan1Register { get { lock (sync) return fan1Reg; } }

        double Elapsed { get { return (DateTime.UtcNow - start).TotalSeconds; } }

        bool Failing { get { double t = Elapsed; return t >= FailFrom && t < FailTo; } }

        void Advance()
        {
            DateTime now = DateTime.UtcNow;
            double dt = (now - last).TotalSeconds;
            last = now;
            double t = Elapsed;
            if (ResetAt >= 0 && t >= ResetAt)
            {
                ResetAt = -1;
                manual = false;
                fan1Reg = 0x00;
                Log.Info("[симуляция] EC сбросил FAN1, как после сна");
            }
            double target = manual ? manualDuty : Math.Max(30, Math.Min(100, 30 + (TempAt(t) - 45) * 1.5));
            pwm = pwm < target ? Math.Min(target, pwm + 2.0 * dt) : Math.Max(target, pwm - 1.0 * dt);
        }

        void Check()
        {
            if (Failing) throw new COMException("[симуляция] WMI недоступен");
            if (!connected) throw new InvalidOperationException("[симуляция] нет подключения");
            Advance();
        }

        public void Connect()
        {
            lock (sync)
            {
                if (Failing) throw new COMException("[симуляция] WMI недоступен");
                connected = true;
            }
        }

        public int ReadCpuTemp()
        {
            lock (sync) { Check(); return TempAt(Elapsed); }
        }

        public void ReadFanRpm(out int fan1, out int fan2)
        {
            lock (sync)
            {
                Check();
                fan1 = pwm < 12 ? 0 : (int)(900 + pwm * 28);
                fan2 = 0;
            }
        }

        public void SetFanDuty(int fan, int duty)
        {
            lock (sync)
            {
                Check();
                if (duty < 0 || duty > Hw.Auto) throw new ArgumentOutOfRangeException("duty");
                if (fan == 2) { fan2Reg = 0x80 | duty; return; }   // single-fan EC ignores FAN2
                if (duty == Hw.Auto) { manual = false; fan1Reg = 0x00; }
                else { manual = true; manualDuty = duty; fan1Reg = 0x80 | duty; }
            }
        }

        public int ReadEcByte(int offset)
        {
            lock (sync)
            {
                Check();
                if (offset == Hw.RegFan1) return fan1Reg;
                if (offset == Hw.RegFan2) return fan2Reg;
                if (offset == 0x70) return TempAt(Elapsed);
                return 0;
            }
        }

        public int GetPowerMode() { lock (sync) { Check(); return powerMode; } }
        public void SetPowerMode(int mode) { lock (sync) { Check(); powerMode = mode; } }
        public int GetFanCount() { lock (sync) { Check(); return 1; } }
        public void Dispose() { lock (sync) connected = false; }
    }
}

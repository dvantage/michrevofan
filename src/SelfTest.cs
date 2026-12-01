using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MichrevoFan
{
    // fanctl-test.exe --selftest
    static class SelfTest
    {
        static int passed, failed;

        public static int Run()
        {
            Check("кривая: интерполяция", TestCurveEval);
            Check("кривая: ошибки разбора", TestCurveErrors);
            Check("регулятор: гистерезис и min_duty", TestRegulator);
            Check("fanctl.ini: разбор, запись ключей, комментарии", TestSettings);
            Check("ответ ReadECReg", TestHexParse);
            Check("калибровка: полный проход", TestCalibrationFull);
            Check("калибровка: прерывание по температуре", TestCalibrationAbort);
            Log.Info(string.Format("самопроверка: пройдено {0}, провалено {1}", passed, failed));
            return failed == 0 ? 0 : 1;
        }

        static void Check(string name, Action test)
        {
            try
            {
                test();
                passed++;
                Log.Info("PASS " + name);
            }
            catch (Exception ex)
            {
                failed++;
                Log.Error("FAIL " + name + ": " + ex.Message);
            }
        }

        static void Expect(bool condition, string what)
        {
            if (!condition) throw new Exception(what);
        }

        static void Equal<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception(what + ": ожидалось " + expected + ", получено " + actual);
        }

        static void TestCurveEval()
        {
            FanCurve c = FanCurve.Parse(Settings.DefaultCurve);
            int[,] cases = { { 30, 30 }, { 45, 30 }, { 50, 33 }, { 55, 35 }, { 60, 40 }, { 70, 56 }, { 72, 60 }, { 76, 70 }, { 87, 100 }, { 99, 100 } };
            for (int i = 0; i < cases.GetLength(0); i++)
                Equal(cases[i, 1], c.Eval(cases[i, 0]), "Eval(" + cases[i, 0] + ")");
            Equal(Settings.DefaultCurve, c.ToString(), "ToString");
        }

        static void TestCurveErrors()
        {
            string[] bad = { "", "45-30", "45:30, 45:40", "45:130", "abc:10" };
            foreach (string s in bad)
            {
                bool threw = false;
                try { FanCurve.Parse(s); }
                catch (FormatException) { threw = true; }
                Expect(threw, "нет ошибки для «" + s + "»");
            }
        }

        static void TestRegulator()
        {
            FanCurve c = FanCurve.Parse(Settings.DefaultCurve);
            var r = new CurveRegulator();
            int[] temps = { 50, 70, 69, 68, 67, 66, 65, 64, 50, 50, 50 };
            int[] expect = { 33, 56, 56, 56, 56, 56, 56, 56, 35, 35, 35 };
            for (int i = 0; i < temps.Length; i++)
                Equal(expect[i], r.Next(c, temps[i], 30, 4, 3), "шаг " + i + " (" + temps[i] + " °C)");
            r.Reset();
            Equal(40, r.Next(c, 20, 40, 4, 3), "min_duty");
        }

        static void TestSettings()
        {
            string dir = Path.Combine(Path.GetTempPath(), "MichrevoFanSelfTest");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "fanctl.ini");
            try
            {
                File.WriteAllText(path, Settings.DefaultIniText(), new UTF8Encoding(true));
                Settings s = Settings.Load(path);
                Equal(FanMode.Curve, s.Mode, "mode");
                Equal(30, s.MinDuty, "min_duty");
                Equal(2000, s.PollMs, "poll_ms");
                Equal("keep", s.PowerMode, "power_mode");
                Equal(Settings.DefaultCurve, s.Curve.ToString(), "curve");

                int comments = CountComments(path);
                Settings.SetKey(path, "mode", "fixed");
                Settings.SetKey(path, "fixed", "70");
                Settings.SetKey(path, "calibration", "100:3400, 0:0");
                Settings t = Settings.Load(path);
                Equal(FanMode.Fixed, t.Mode, "mode после записи");
                Equal(70, t.FixedDuty, "fixed после записи");
                Equal("100:3400, 0:0", t.Calibration, "calibration после записи");
                Equal(comments, CountComments(path), "число комментариев");

                File.WriteAllText(path, "mode = turbo\r\n", Encoding.UTF8);
                bool threw = false;
                try { Settings.Load(path); }
                catch (FormatException) { threw = true; }
                Expect(threw, "mode = turbo должен давать ошибку");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        static int CountComments(string path)
        {
            int n = 0;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                if (line.TrimStart().StartsWith(";")) n++;
            return n;
        }

        static void TestHexParse()
        {
            byte[] b = WmiFanHardware.ParseHexList("0x00,0x01,0x00,0x00,0x00,0x00,0x00,0x00");
            Equal(8, b.Length, "длина");
            Equal((byte)1, b[1], "значение");
            b = WmiFanHardware.ParseHexList("0x00,0xE5,0x00\0");
            Equal((byte)0xE5, b[1], "NUL в конце");
            Equal(0, WmiFanHardware.ParseHexList("мусор").Length, "мусор");
            Equal(0, WmiFanHardware.ParseHexList(null).Length, "null");
        }

        // EC-like fan: ramps +95 rpm/s up and -48 rpm/s down towards 900 + 28 * duty, stops at <= 10 %.
        static void TestCalibrationFull()
        {
            var now = new DateTime(2026, 1, 1);
            var cal = new Calibration();
            cal.Clock = () => now;
            double rpm = 1800;
            int duty = cal.Update(50, (int)rpm);
            for (int guard = 0; !cal.Done && guard < 2000; guard++)
            {
                now = now.AddSeconds(1);
                double target = duty <= 10 ? 0 : 900 + duty * 28;
                rpm = rpm < target ? Math.Min(target, rpm + 95) : Math.Max(target, rpm - 48);
                duty = cal.Update(50, (int)rpm);
            }
            Expect(cal.Done && !cal.Aborted, "не завершилась: " + cal.Text);
            string res = cal.ResultString;
            Equal("100:3700, 70:2860, 50:2300, 40:2020, 30:1740, 20:1460, 0:0", res, "результат");
        }

        static void TestCalibrationAbort()
        {
            var now = new DateTime(2026, 1, 1);
            var cal = new Calibration();
            cal.Clock = () => now;
            cal.Update(60, 2000);
            now = now.AddSeconds(1);
            cal.Update(Calibration.AbortTemp, 2100);
            Expect(cal.Done && cal.Aborted, "не прервалась на " + Calibration.AbortTemp + " °C");
        }
    }
}

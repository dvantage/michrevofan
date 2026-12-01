using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MichrevoFan
{
    enum FanMode { Auto, Curve, Fixed }

    struct CurvePoint
    {
        public readonly int Temp;
        public readonly int Duty;

        public CurvePoint(int temp, int duty)
        {
            Temp = temp;
            Duty = duty;
        }
    }

    // Piecewise-linear CPU temperature (C) -> duty (%) curve.
    sealed class FanCurve
    {
        readonly CurvePoint[] points;

        public FanCurve(IList<CurvePoint> list)
        {
            if (list == null || list.Count == 0) throw new FormatException("профиль пуст");
            var sorted = new List<CurvePoint>(list);
            sorted.Sort((a, b) => a.Temp.CompareTo(b.Temp));
            for (int i = 0; i < sorted.Count; i++)
            {
                if (sorted[i].Duty < 0 || sorted[i].Duty > 100)
                    throw new FormatException("мощность " + sorted[i].Duty + " вне 0..100");
                if (sorted[i].Temp < 0 || sorted[i].Temp > 110)
                    throw new FormatException("температура " + sorted[i].Temp + " вне 0..110");
                if (i > 0 && sorted[i].Temp == sorted[i - 1].Temp)
                    throw new FormatException("температура " + sorted[i].Temp + " встречается дважды");
            }
            points = sorted.ToArray();
        }

        public int Eval(int temp)
        {
            if (temp <= points[0].Temp) return points[0].Duty;
            for (int i = 1; i < points.Length; i++)
            {
                if (temp <= points[i].Temp)
                {
                    CurvePoint a = points[i - 1], b = points[i];
                    double k = (double)(temp - a.Temp) / (b.Temp - a.Temp);
                    return (int)Math.Round(a.Duty + k * (b.Duty - a.Duty), MidpointRounding.AwayFromZero);
                }
            }
            return points[points.Length - 1].Duty;
        }

        public CurvePoint[] GetPoints() { return (CurvePoint[])points.Clone(); }

        public static FanCurve Parse(string text)
        {
            var list = new List<CurvePoint>();
            foreach (string part in (text ?? "").Split(','))
            {
                string p = part.Trim();
                if (p.Length == 0) continue;
                string[] kv = p.Split(':');
                if (kv.Length != 2) throw new FormatException("точка «" + p + "» должна иметь вид температура:мощность");
                list.Add(new CurvePoint(Settings.ParseInt(kv[0]), Settings.ParseInt(kv[1])));
            }
            return new FanCurve(list);
        }

        public override string ToString()
        {
            var parts = new string[points.Length];
            for (int i = 0; i < points.Length; i++)
                parts[i] = points[i].Temp.ToString(CultureInfo.InvariantCulture) + ":" + points[i].Duty.ToString(CultureInfo.InvariantCulture);
            return string.Join(", ", parts);
        }
    }

    // fanctl.ini: "key = value" lines, ';' or '#' starts a comment line.
    sealed class Settings
    {
        public const string DefaultCurve = "45:30, 55:35, 65:45, 72:60, 80:80, 87:100";
        public const int MinPollMs = 250, MaxPollMs = 60000;
        public const int MinDownPolls = 1, MaxDownPolls = 60;

        public FanMode Mode = FanMode.Curve;
        public int FixedDuty = 50;
        public FanCurve Curve = FanCurve.Parse(DefaultCurve);
        public int MinDuty = 30;
        public int Hysteresis = 4;
        public int DownPolls = 3;
        public int PollMs = 2000;
        public int EmergencyTemp = 90;
        public string PowerMode = "keep";
        public string Calibration = "";

        public Settings Clone() { return (Settings)MemberwiseClone(); }

        public static Settings Load(string path)
        {
            var s = new Settings();
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            for (int n = 0; n < lines.Length; n++)
            {
                string line = lines[n].Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) throw new FormatException(string.Format("строка {0}: нет знака «=»", n + 1));
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                string value = line.Substring(eq + 1).Trim();
                try { s.Set(key, value); }
                catch (FormatException ex) { throw new FormatException(string.Format("строка {0}, {1}: {2}", n + 1, key, ex.Message)); }
                catch (OverflowException) { throw new FormatException(string.Format("строка {0}, {1}: слишком большое число", n + 1, key)); }
            }
            return s;
        }

        void Set(string key, string value)
        {
            switch (key)
            {
                case "mode": Mode = ParseMode(value); break;
                case "fixed": FixedDuty = Range(value, 0, 100); break;
                case "curve": Curve = FanCurve.Parse(value); break;
                case "min_duty": MinDuty = Range(value, 0, 100); break;
                case "hysteresis": Hysteresis = Range(value, 0, 20); break;
                case "down_polls": DownPolls = Range(value, MinDownPolls, MaxDownPolls); break;
                case "poll_ms": PollMs = Range(value, MinPollMs, MaxPollMs); break;
                case "emergency_temp": EmergencyTemp = Range(value, 60, 105); break;
                case "power_mode": PowerMode = ParsePower(value); break;
                case "calibration": Calibration = value; break;
                default: Log.Warn("fanctl.ini: неизвестный параметр «" + key + "»"); break;
            }
        }

        static FanMode ParseMode(string v)
        {
            switch (v.ToLowerInvariant())
            {
                case "auto": return FanMode.Auto;
                case "curve": return FanMode.Curve;
                case "fixed": return FanMode.Fixed;
            }
            throw new FormatException("ожидается auto, curve или fixed, а не «" + v + "»");
        }

        static string ParsePower(string v)
        {
            string s = v.ToLowerInvariant();
            if (s == "keep" || s == "silence" || s == "balance" || s == "performance") return s;
            throw new FormatException("ожидается keep, silence, balance или performance, а не «" + v + "»");
        }

        static int Range(string v, int min, int max)
        {
            int x = ParseInt(v);
            if (x < min || x > max) throw new FormatException(string.Format("{0} вне диапазона {1}..{2}", x, min, max));
            return x;
        }

        public static int ParseInt(string v)
        {
            return int.Parse(v.Trim().TrimEnd('%').Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        // Replaces "key = ..." in place (or appends it), keeping comments and everything else.
        public static void SetKey(string path, string key, string value)
        {
            SetKeys(path, new[] { new KeyValuePair<string, string>(key, value) });
        }

        public static void SetKeys(string path, IList<KeyValuePair<string, string>> pairs)
        {
            var lines = new List<string>(File.Exists(path) ? File.ReadAllLines(path, Encoding.UTF8) : new string[0]);
            foreach (KeyValuePair<string, string> kv in pairs) Upsert(lines, kv.Key, kv.Value);
            File.WriteAllLines(path, lines.ToArray(), new UTF8Encoding(true));
        }

        static void Upsert(List<string> lines, string key, string value)
        {
            string newLine = key + " = " + value;
            for (int i = 0; i < lines.Count; i++)
            {
                string t = lines[i].Trim();
                if (t.Length == 0 || t[0] == ';' || t[0] == '#') continue;
                int eq = t.IndexOf('=');
                if (eq > 0 && string.Equals(t.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = newLine;
                    return;
                }
            }
            lines.Add(newLine);
        }

        public static string DefaultIniText()
        {
            const string text = @"; Настройки MichrevoFan. Формат: ключ = значение. Строки, начинающиеся с ; или #, — комментарии.
; После сохранения файл перечитывается сам.

; Режим при запуске: auto — авто (EC), curve — по профилю, fixed — постоянная мощность
mode = curve

; Мощность для режима fixed, %
fixed = 50

; Профиль вентилятора: температура CPU (°C) : мощность (%), через запятую.
; Между точками мощность меняется линейно, за краями — как в крайней точке.
curve = 45:30, 55:35, 65:45, 72:60, 80:80, 87:100

; Нижний предел мощности в режимах curve и fixed, %.
; Не ставьте меньше 30, пока калибровка не покажет, где вентилятор останавливается.
min_duty = 30

; Гистерезис при снижении оборотов, °C: вентилятор замедлится, только когда профиль
; даже при температуре на столько градусов выше даст меньшую мощность.
hysteresis = 4

; Сколько опросов подряд должна держаться меньшая мощность, прежде чем вентилятор замедлится
down_polls = 3

; Период опроса, мс
poll_ms = 2000

; Аварийный порог, °C: в режимах curve и fixed вентилятор уходит на 100 %
; и остаётся там, пока температура не опустится на 5 °C ниже порога
emergency_temp = 90

; Режим питания при запуске: keep — не трогать, silence — 35 Вт, balance — 45 Вт, performance — 65 Вт.
; Выбор в меню сохраняется сюда.
power_mode = keep

; Результат последней калибровки (мощность:обороты). Заполняется программой.
calibration =
";
            return text.Replace("\r\n", "\n").Replace("\n", "\r\n");
        }
    }
}

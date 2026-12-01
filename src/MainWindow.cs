using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace MichrevoFan
{
    // What the window asks of the application (TrayApp; a stub for screenshots).
    interface IFanUi
    {
        bool Exiting { get; }
        void SelectMode(FanMode mode, int fixedDuty);
        void SelectPower(int powerMode);
        void ToggleCalibration();
        bool ApplyCurveSettings(string curve, int minDuty, int hysteresis, int emergencyTemp, out Settings applied, out string error);
        void ShowSettings();
        void OpenLog();
    }

    sealed class MainWindow : Form
    {
        const string CalibrationCaption = "Калибровка вентилятора";
        static readonly int[] PowerByIndex = { Hw.PowerSilence, Hw.PowerBalance, Hw.PowerPerformance };

        readonly IFanUi app;
        readonly float k;
        readonly StatTile tileTemp, tileRpm, tileDuty, tilePower;
        readonly Label statusLabel, fixedCaption, fixedValue, lblMin, lblHyst, lblEmerg, dirtyLabel, calibLabel;
        readonly Card fanCard, powerCard, historyCard, curveCard;
        readonly ToggleGroup modeGroup, powerGroup;
        readonly Slider fixedSlider;
        readonly HistoryChart chart;
        readonly CurveEditor editor;
        readonly NumericUpDown numMin, numHyst, numEmerg;
        readonly Button btnApply, btnRevert, btnDefaults, btnCalib, btnSettings, btnLog, btnHide;
        readonly ToolTip tips;
        Settings saved;
        bool dirty, loading;

        public MainWindow(IFanUi owner, Settings settings, FanStatus status, bool mock)
        {
            app = owner;
            k = Theme.Scale;
            SuspendLayout();
            Text = mock ? "MichrevoFan [симуляция]" : "MichrevoFan";
            Font = new Font("Segoe UI", 9.75f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(K(1080), K(740));
            MinimumSize = new Size(K(920), K(680));
            DoubleBuffered = true;
            LoadAppIcon();

            tileTemp = new StatTile("Температура CPU");
            tileRpm = new StatTile("Вентилятор");
            tileDuty = new StatTile("Мощность");
            tilePower = new StatTile("Режим питания");
            statusLabel = MakeLabel("", Theme.Muted, Theme.Back);
            statusLabel.AutoEllipsis = true;

            fanCard = new Card("Вентилятор");
            modeGroup = new ToggleGroup("Авто (EC)", "По профилю", "Постоянно");
            modeGroup.Committed += delegate { app.SelectMode((FanMode)modeGroup.Selected, fixedSlider.Value); };
            fixedCaption = MakeLabel("Постоянная мощность", Theme.Muted, Theme.Card);
            fixedSlider = new Slider();
            fixedSlider.ValueChanged += delegate { fixedValue.Text = fixedSlider.Value + " %"; };
            fixedSlider.Committed += delegate { app.SelectMode(FanMode.Fixed, fixedSlider.Value); };
            fixedValue = MakeLabel("50 %", Theme.Text, Theme.Card);
            fixedValue.TextAlign = ContentAlignment.MiddleRight;
            fanCard.Controls.AddRange(new Control[] { modeGroup, fixedCaption, fixedSlider, fixedValue });

            powerCard = new Card("Режим питания");
            powerGroup = new ToggleGroup("Тихий\n35 Вт", "Баланс\n45 Вт", "Максимум\n65 Вт");
            powerGroup.Committed += delegate { app.SelectPower(PowerByIndex[powerGroup.Selected]); };
            powerCard.Controls.Add(powerGroup);

            historyCard = new Card("История за 10 минут");
            chart = new HistoryChart();
            historyCard.Controls.Add(chart);

            curveCard = new Card("Профиль вентилятора");
            editor = new CurveEditor();
            editor.CurveChanged += delegate { SetDirty(true); };
            lblMin = MakeLabel("Минимум, %", Theme.Muted, Theme.Card);
            numMin = Theme.MakeNumber(0, 100);
            numMin.ValueChanged += delegate
            {
                if (loading) return;
                editor.MinDuty = (int)numMin.Value;
                SetDirty(true);
            };
            lblHyst = MakeLabel("Гистерезис, °C", Theme.Muted, Theme.Card);
            numHyst = Theme.MakeNumber(0, 20);
            numHyst.ValueChanged += delegate { if (!loading) SetDirty(true); };
            lblEmerg = MakeLabel("Авария, °C", Theme.Muted, Theme.Card);
            numEmerg = Theme.MakeNumber(60, 105);
            numEmerg.ValueChanged += delegate
            {
                if (loading) return;
                editor.EmergencyTemp = (int)numEmerg.Value;
                SetDirty(true);
            };
            btnApply = Theme.MakeButton("Применить", true);
            btnApply.Click += delegate { ApplyCurve(); };
            btnRevert = Theme.MakeButton("Отменить", false);
            btnRevert.Click += delegate { LoadSettingsIntoUi(saved); };
            btnDefaults = Theme.MakeButton("По умолчанию", false);
            btnDefaults.Click += delegate { ResetDefaults(); };
            dirtyLabel = MakeLabel("", Theme.Warm, Theme.Card);
            dirtyLabel.AutoEllipsis = true;
            curveCard.Controls.AddRange(new Control[] { editor, lblMin, numMin, lblHyst, numHyst, lblEmerg, numEmerg, btnApply, btnRevert, btnDefaults, dirtyLabel });

            btnCalib = Theme.MakeButton(CalibrationCaption, false);
            btnCalib.Click += delegate { app.ToggleCalibration(); };
            calibLabel = MakeLabel("", Theme.Muted, Theme.Back);
            calibLabel.AutoEllipsis = true;
            calibLabel.Font = new Font("Segoe UI", 8.25f);
            btnSettings = Theme.MakeButton("Настройки", false);
            btnSettings.Click += delegate { app.ShowSettings(); };
            btnLog = Theme.MakeButton("Журнал", false);
            btnLog.Click += delegate { app.OpenLog(); };
            btnHide = Theme.MakeButton("Выход", false);
            btnHide.Click += delegate { Close(); };
            tips = new ToolTip();
            tips.SetToolTip(btnLog, "Открыть журнал работы");
            tips.SetToolTip(btnCalib, "Записать обороты вентилятора на 100…0 %, займёт 2–4 минуты");

            Controls.AddRange(new Control[] { tileTemp, tileRpm, tileDuty, tilePower, statusLabel, fanCard, powerCard, historyCard, curveCard,
                btnCalib, calibLabel, btnSettings, btnLog, btnHide });
            ResumeLayout(false);

            LoadSettingsIntoUi(settings);
            UpdateStatus(status);
            PerformLayout();
        }

        int K(double v) { return (int)Math.Round(v * k); }

        void LoadAppIcon()
        {
            try
            {
                using (Stream s = typeof(MainWindow).Assembly.GetManifestResourceStream("MichrevoFan.app.ico"))
                    if (s != null) Icon = new Icon(s);
            }
            catch (Exception ex)
            {
                Log.Warn("нет значка приложения: " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- layout

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            if (btnHide == null) return;   // still constructing
            int W = ClientSize.Width, H = ClientSize.Height;
            int m = K(16), g = K(12);

            int tileH = K(100);
            int tileW = (W - 2 * m - 3 * g) / 4;
            StatTile[] tiles = { tileTemp, tileRpm, tileDuty, tilePower };
            for (int i = 0; i < tiles.Length; i++) tiles[i].Bounds = new Rectangle(m + i * (tileW + g), m, tileW, tileH);

            int y = m + tileH + K(8);
            statusLabel.Bounds = new Rectangle(m + K(4), y, W - 2 * m - K(8), K(24));
            y += statusLabel.Text.Length == 0 ? K(4) : K(32);

            int barH = K(34);
            int barY = H - m - barH;
            int bottom = barY - g;
            int leftW = Math.Max(K(370), (W - 2 * m - g) * 37 / 100);
            int rightX = m + leftW + g;
            int fanH = K(150), powerH = K(112);

            fanCard.Bounds = new Rectangle(m, y, leftW, fanH);
            powerCard.Bounds = new Rectangle(m, y + fanH + g, leftW, powerH);
            int histY = y + fanH + g + powerH + g;
            historyCard.Bounds = new Rectangle(m, histY, leftW, Math.Max(K(140), bottom - histY));
            curveCard.Bounds = new Rectangle(rightX, y, W - m - rightX, bottom - y);

            btnHide.Bounds = new Rectangle(W - m - K(120), barY, K(120), barH);
            btnLog.Bounds = new Rectangle(btnHide.Left - K(8) - K(100), barY, K(100), barH);
            btnSettings.Bounds = new Rectangle(btnLog.Left - K(8) - K(110), barY, K(110), barH);
            btnCalib.Bounds = new Rectangle(m, barY, K(230), barH);
            calibLabel.Bounds = new Rectangle(btnCalib.Right + K(14), barY - K(4), Math.Max(0, btnSettings.Left - K(14) - btnCalib.Right - K(14)), barH + K(8));

            int pad = K(16);
            int cw = fanCard.Width;
            modeGroup.Bounds = new Rectangle(pad, K(44), cw - 2 * pad, K(38));
            fixedCaption.Bounds = new Rectangle(pad, K(94), cw - 2 * pad - K(70), K(20));
            fixedSlider.Bounds = new Rectangle(pad - K(6), K(114), cw - 2 * pad - K(58), K(28));
            fixedValue.Bounds = new Rectangle(cw - pad - K(64), K(113), K(64), K(30));

            powerGroup.Bounds = new Rectangle(pad, K(44), powerCard.Width - 2 * pad, K(52));

            chart.Bounds = new Rectangle(K(8), K(42), historyCard.Width - K(16), historyCard.Height - K(50));

            int ch = curveCard.Height, cwid = curveCard.Width;
            int rowButtons = ch - K(16) - K(34);
            int rowNumbers = rowButtons - K(12) - K(30);
            editor.Bounds = new Rectangle(K(8), K(42), cwid - K(16), rowNumbers - K(12) - K(42));
            int x = pad;
            PlaceField(lblMin, numMin, ref x, rowNumbers, K(94));
            PlaceField(lblHyst, numHyst, ref x, rowNumbers, K(112));
            PlaceField(lblEmerg, numEmerg, ref x, rowNumbers, K(84));
            btnApply.Bounds = new Rectangle(pad, rowButtons, K(130), K(34));
            btnRevert.Bounds = new Rectangle(btnApply.Right + K(8), rowButtons, K(110), K(34));
            btnDefaults.Bounds = new Rectangle(btnRevert.Right + K(8), rowButtons, K(140), K(34));
            dirtyLabel.Bounds = new Rectangle(btnDefaults.Right + K(14), rowButtons, Math.Max(0, cwid - pad - btnDefaults.Right - K(14)), K(34));
        }

        void PlaceField(Label label, NumericUpDown num, ref int x, int y, int labelW)
        {
            label.Bounds = new Rectangle(x, y, labelW, K(30));
            num.Bounds = new Rectangle(x + labelW + K(4), y + K(2), K(62), K(28));
            x = num.Right + K(22);
        }

        // ---------------------------------------------------------------- data in

        public void UpdateStatus(FanStatus s)
        {
            bool err = s.Error != null;
            tileTemp.Set(!err && s.CpuTemp > 0 ? s.CpuTemp + " °C" : "—", Theme.ForTemp(err ? -1 : s.CpuTemp),
                s.Emergency ? "перегрев: вентилятор на 100 %" : null);
            tileRpm.Set(!err && s.Rpm >= 0 ? s.Rpm + " об/мин" : "—", Theme.Text,
                !err && s.Rpm == 0 ? "вентилятор стоит" : null);
            string duty = s.Duty == Hw.Auto ? "авто" : s.Duty >= 0 ? s.Duty + " %" : "—";
            tileDuty.Set(duty, s.Emergency ? Theme.Hot : Theme.Text, ModeCaption(s));
            tilePower.Set(PowerTitle(s.PowerMode), Theme.Text, PowerWatts(s.PowerMode));

            modeGroup.Selected = (int)s.Mode;
            powerGroup.Selected = Array.IndexOf(PowerByIndex, s.PowerMode);
            if (!fixedSlider.Dragging)
            {
                fixedSlider.Value = s.FixedDuty;
                fixedValue.Text = fixedSlider.Value + " %";
            }
            editor.SetLive(err ? -1 : s.CpuTemp, s.Duty, s.Mode == FanMode.Curve && !s.Calibrating && !s.Emergency);
            if (!err && s.CpuTemp > 0) chart.Add(s.CpuTemp, s.Rpm, s.Duty);
            btnCalib.Text = s.Calibrating ? "Остановить калибровку" : CalibrationCaption;
            SetStatusLine(s);
        }

        void SetStatusLine(FanStatus s)
        {
            string text;
            Color color;
            if (s.Error != null) { text = "Ошибка: " + s.Error + ". Пробую отдать вентилятор EC и переподключиться."; color = Theme.Hot; }
            else if (s.Calibrating) { text = (s.CalibrationText ?? "калибровка") + ". Не нагружайте компьютер, пока она идёт."; color = Theme.Rpm; }
            else if (s.Emergency) { text = "Перегрев: вентилятор на 100 %, пока CPU не остынет на 5 °C."; color = Theme.Hot; }
            else if (s.ControlCenterRunning) { text = "Запущен ControlCenter: он пишет в те же регистры EC и перебивает команды. Закройте его."; color = Theme.Warm; }
            else if (s.ForeignControl) { text = "Вентилятором управляет другая программа."; color = Theme.Warm; }
            else
            {
                text = "";
                color = Theme.Muted;
            }
            statusLabel.Text = text;
            statusLabel.ForeColor = color;
            statusLabel.Visible = text.Length > 0;
        }

        static string ModeCaption(FanStatus s)
        {
            if (s.Calibrating) return "калибровка";
            if (s.Emergency) return "перегрев";
            switch (s.Mode)
            {
                case FanMode.Auto: return "прошивка EC";
                case FanMode.Curve: return "по профилю";
                default: return "постоянная";
            }
        }

        static string PowerTitle(int pm)
        {
            switch (pm)
            {
                case Hw.PowerSilence: return "Тихий";
                case Hw.PowerBalance: return "Баланс";
                case Hw.PowerPerformance: return "Максимум";
                default: return "—";
            }
        }

        static string PowerWatts(int pm)
        {
            switch (pm)
            {
                case Hw.PowerSilence: return "лимит CPU 35 Вт";
                case Hw.PowerBalance: return "лимит CPU 45 Вт";
                case Hw.PowerPerformance: return "лимит CPU 65 Вт";
                default: return null;
            }
        }

        public void LoadSettingsIntoUi(Settings s)
        {
            loading = true;
            try
            {
                saved = s.Clone();
                editor.SetCurve(s.Curve);
                editor.MinDuty = s.MinDuty;
                editor.EmergencyTemp = s.EmergencyTemp;
                numMin.Value = s.MinDuty;
                numHyst.Value = s.Hysteresis;
                numEmerg.Value = s.EmergencyTemp;
                fixedSlider.Minimum = s.MinDuty;
                fixedSlider.Maximum = 100;
                fixedValue.Text = fixedSlider.Value + " %";
                SetCalibration(s.Calibration);
            }
            finally
            {
                loading = false;
            }
            SetDirty(false);
        }

        // fanctl.ini was edited by hand: take it unless the user is in the middle of editing the curve
        public void OnSettingsChangedOutside(Settings s)
        {
            if (!dirty)
            {
                LoadSettingsIntoUi(s);
                return;
            }
            saved = s.Clone();
            fixedSlider.Minimum = s.MinDuty;
            SetCalibration(s.Calibration);
            dirtyLabel.Text = "fanctl.ini изменён снаружи — «Отменить» загрузит его";
        }

        public void SetCalibration(string result)
        {
            if (string.IsNullOrEmpty(result))
            {
                calibLabel.Text = "";
                return;
            }
            var parts = new List<string>();
            foreach (string p in result.Split(','))
            {
                string[] kv = p.Trim().Split(':');
                if (kv.Length != 2) continue;
                string rpm = kv[1].Trim();
                parts.Add(kv[0].Trim() + "% " + (rpm == "0" ? "стоп" : rpm));
            }
            calibLabel.Text = "Калибровка, об/мин: " + string.Join(" · ", parts.ToArray());
        }

        // ---------------------------------------------------------------- curve editing

        void SetDirty(bool value)
        {
            if (loading) return;
            dirty = value;
            btnApply.Enabled = value;
            btnApply.BackColor = value ? Theme.Accent : Theme.Hover;
            btnApply.FlatAppearance.BorderColor = value ? Theme.Accent : Theme.Border;
            btnRevert.Enabled = value;
            dirtyLabel.Text = value ? "Есть несохранённые изменения" : "";
        }

        void ApplyCurve()
        {
            string curve;
            try { curve = editor.GetCurve().ToString(); }
            catch (FormatException ex)
            {
                MessageBox.Show(this, ex.Message, "Профиль вентилятора", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Settings applied;
            string error;
            if (!app.ApplyCurveSettings(curve, (int)numMin.Value, (int)numHyst.Value, (int)numEmerg.Value, out applied, out error))
            {
                MessageBox.Show(this, error, "Не удалось применить", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            LoadSettingsIntoUi(applied);
        }

        void ResetDefaults()
        {
            var d = new Settings();
            loading = true;
            try
            {
                editor.SetCurve(d.Curve);
                editor.MinDuty = d.MinDuty;
                editor.EmergencyTemp = d.EmergencyTemp;
                numMin.Value = d.MinDuty;
                numHyst.Value = d.Hysteresis;
                numEmerg.Value = d.EmergencyTemp;
            }
            finally
            {
                loading = false;
            }
            SetDirty(true);
        }

        // ---------------------------------------------------------------- window behaviour

        public void ShowAndActivate()
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            TopMost = true;    // bring to front even when another process asked us to show
            TopMost = false;
            Activate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !app.Exiting)
            {
                e.Cancel = true;   // the fan keeps being controlled; the tray icon brings the window back
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.UseDarkTitleBar(Handle);
        }

        internal void FillDemoHistory()
        {
            DateTime now = DateTime.UtcNow;
            var rnd = new Random(7);
            FanCurve c = FanCurve.Parse(Settings.DefaultCurve);
            for (int i = 300; i >= 0; i--)
            {
                double t = i * 2.0;
                int temp = (int)Math.Round(57 + 8 * Math.Sin(t / 75.0) + 7 * Math.Max(0, Math.Sin(t / 21.0)) + rnd.NextDouble() * 2);
                int duty = Math.Max(30, c.Eval(temp));
                chart.AddSample(now.AddSeconds(-t), temp, 900 + duty * 28 + rnd.Next(-25, 25), duty);
            }
        }

        // ---------------------------------------------------------------- styling helpers

        static Label MakeLabel(string text, Color fore, Color back)
        {
            var l = new Label();
            l.Text = text;
            l.ForeColor = fore;
            l.BackColor = back;
            l.AutoSize = false;
            l.UseMnemonic = false;
            l.TextAlign = ContentAlignment.MiddleLeft;
            return l;
        }

    }

    // For --screenshot: the window without a running application behind it.
    sealed class NullUi : IFanUi
    {
        public bool Exiting { get { return true; } }
        public void SelectMode(FanMode mode, int fixedDuty) { }
        public void SelectPower(int powerMode) { }
        public void ToggleCalibration() { }

        public bool ApplyCurveSettings(string curve, int minDuty, int hysteresis, int emergencyTemp, out Settings applied, out string error)
        {
            applied = null;
            error = "нет приложения";
            return false;
        }

        public void ShowSettings() { }
        public void OpenLog() { }
    }
}

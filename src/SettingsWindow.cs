using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MichrevoFan
{
    sealed class SettingsWindow : Form
    {
        readonly Label startupStatus;
        readonly CheckBox startupCheckBox;
        readonly LinkLabel startupRetry;
        readonly NumericUpDown pollMs, downPolls;
        readonly int originalPollMs, originalDownPolls;
        readonly Action<int?, int?> savePolling;

        public SettingsWindow(Settings settings, bool mock, Action<int?, int?> savePolling)
        {
            this.savePolling = savePolling;
            originalPollMs = settings.PollMs;
            originalDownPolls = settings.DownPolls;
            Text = "Настройки MichrevoFan";
            Font = new Font("Segoe UI", 9.75f);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(K(530), K(246));
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ShowIcon = false;
            MinimizeBox = false;
            MaximizeBox = false;

            startupCheckBox = new CheckBox
            {
                Text = "Запускать при входе в Windows",
                Bounds = BoundsAt(16, 14, 498, 28),
                AutoCheck = false,
                CheckState = CheckState.Indeterminate,
                Enabled = false,
                BackColor = Theme.Back,
                ForeColor = Theme.Text,
                Cursor = Cursors.Hand
            };
            startupCheckBox.Click += async delegate { await UpdateStartup(!startupCheckBox.Checked); };
            startupStatus = MakeLabel("Не удалось проверить автозапуск.", 16, 42, 350, 22);
            startupStatus.BackColor = Theme.Back;
            startupStatus.ForeColor = Theme.Warm;
            startupStatus.Visible = false;
            startupRetry = new LinkLabel
            {
                Text = "Повторить",
                Bounds = BoundsAt(414, 42, 100, 22),
                TextAlign = ContentAlignment.MiddleRight,
                BackColor = Theme.Back,
                LinkColor = Theme.Rpm,
                ActiveLinkColor = Theme.Text,
                Visible = false
            };
            startupRetry.LinkClicked += async delegate { await UpdateStartup(null); };

            var polling = new Card("Опрос датчиков");
            polling.Bounds = BoundsAt(16, 66, 498, 122);
            var pollLabel = MakeLabel("Интервал опроса, мс", 16, 38, 346, 30);
            var downLabel = MakeLabel("Опросов подряд перед снижением мощности", 16, 76, 346, 30);
            pollMs = Theme.MakeNumber(Settings.MinPollMs, Settings.MaxPollMs);
            pollMs.Value = originalPollMs;
            pollMs.Increment = 250;
            pollMs.AccessibleName = pollLabel.Text;
            pollMs.Bounds = BoundsAt(370, 41, 112, 28);
            downPolls = Theme.MakeNumber(Settings.MinDownPolls, Settings.MaxDownPolls);
            downPolls.Value = originalDownPolls;
            downPolls.AccessibleName = downLabel.Text;
            downPolls.Bounds = BoundsAt(370, 79, 112, 28);
            polling.Controls.AddRange(new Control[] { pollLabel, pollMs, downLabel, downPolls });

            var save = Theme.MakeButton("Сохранить", true);
            save.Bounds = BoundsAt(248, 200, 128, 34);
            save.Click += delegate { Save(); };
            var close = Theme.MakeButton("Закрыть", false);
            close.Bounds = BoundsAt(386, 200, 128, 34);
            close.DialogResult = DialogResult.Cancel;
            Controls.AddRange(new Control[] { startupCheckBox, startupStatus, startupRetry, polling, save, close });
            AcceptButton = save;
            CancelButton = close;
            if (!mock) Shown += async delegate { await UpdateStartup(null); };
        }

        async Task UpdateStartup(bool? enabled)
        {
            startupCheckBox.Enabled = false;
            startupStatus.Visible = false;
            startupRetry.Visible = false;
            try
            {
                bool isEnabled = await Task.Run(() =>
                {
                    if (enabled.HasValue) StartupTask.SetEnabled(enabled.Value);
                    return StartupTask.IsEnabled();
                });
                if (IsDisposed) return;
                startupCheckBox.CheckState = isEnabled ? CheckState.Checked : CheckState.Unchecked;
                startupCheckBox.Enabled = true;
            }
            catch (Exception ex)
            {
                Log.Error("ошибка задачи автозапуска", ex);
                if (IsDisposed) return;
                startupCheckBox.CheckState = CheckState.Indeterminate;
                startupStatus.Visible = true;
                startupRetry.Visible = true;
                if (enabled.HasValue)
                    MessageBox.Show(this, ex.Message, "Автозапуск", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void Save()
        {
            int ms = (int)pollMs.Value, count = (int)downPolls.Value;
            try
            {
                if (ms != originalPollMs || count != originalDownPolls)
                    savePolling(ms != originalPollMs ? ms : (int?)null, count != originalDownPolls ? count : (int?)null);
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                Log.Error("не удалось сохранить параметры опроса", ex);
                MessageBox.Show(this, ex.Message, "Не удалось сохранить настройки", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        Label MakeLabel(string text, int x, int y, int width, int height)
        {
            return new Label
            {
                Text = text,
                Bounds = BoundsAt(x, y, width, height),
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Theme.Card,
                ForeColor = Theme.Muted
            };
        }

        static Rectangle BoundsAt(int x, int y, int width, int height)
        {
            return new Rectangle(K(x), K(y), K(width), K(height));
        }

        static int K(int value) { return (int)Math.Round(value * Theme.Scale); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.UseDarkTitleBar(Handle);
        }
    }
}

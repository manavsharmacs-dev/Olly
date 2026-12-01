using System;
using System.Drawing;
using System.Windows.Forms;
using OllyCore;

namespace OllyWin
{
    /// <summary>Olly's settings window. Every change applies (and saves) immediately.</summary>
    internal sealed class SettingsForm : Form
    {
        private readonly OllySettings s;
        private readonly Action changed;
        private readonly TableLayoutPanel grid;
        private readonly CheckBox loginBox;

        public SettingsForm(OllySettings settings, Action onChanged)
        {
            s = settings;
            changed = onChanged;

            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Olly Settings 🦧";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Font = new Font("Segoe UI", 9.5f);
            Padding = new Padding(16);

            grid = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            Header("Olly");
            Slider("Size", "Tiny", "Big", 15, 40, (int)Math.Round(s.Size * 10), v => s.Size = v / 10.0);
            Slider("Swinginess", "Calm", "Wild", 0, 100, (int)Math.Round(s.Swing * 100), v => s.Swing = v / 100.0);
            Slider("Activity", "Lazy", "Hyper", 3, 20, (int)Math.Round(s.Activity * 10), v => s.Activity = v / 10.0);
            Choice("Talks to himself", new[] { "Quiet", "Sometimes", "Chatty" }, s.Chattiness, v => s.Chattiness = v);
            Choice("Throws poop 💩", new[] { "Never", "Rarely", "Sometimes", "Often" }, s.PoopFrequency, v => s.PoopFrequency = v);
            Choice("Olly appears", new[] { "Above all windows", "Behind windows (on the desktop)" }, s.AlwaysOnTop ? 0 : 1, v => s.AlwaysOnTop = v == 0);
            Check("Grab things automatically while carried", s.AutoGrab, v => s.AutoGrab = v);
            Check("Click a spot to drop him off while carrying", s.ClickToDrop, v => s.ClickToDrop = v);
            Check("Let him grab desktop icons", s.GrabDesktopIcons, v => s.GrabDesktopIcons = v);
            Check("Show grab spots (green lines)", s.ShowGrabSpots, v => s.ShowGrabSpots = v);
            Check("Battery saver (smoother off, 30 fps)", s.BatterySaver, v => s.BatterySaver = v);
            loginBox = Check("Open Olly when I sign in to Windows", SettingsStore.LaunchAtLogin, v =>
            {
                SettingsStore.LaunchAtLogin = v;
            });

            Header("Chat");
            TextRow("API key", s.ApiKey, v => s.ApiKey = v.Trim(), true);
            TextRow("API address", s.ApiBase, v => s.ApiBase = v.Trim(), false);
            TextRow("Model", s.ApiModel, v => s.ApiModel = v.Trim(), false);
            var note = new Label
            {
                Text = "Works with DeepSeek or any OpenAI-compatible API.",
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(3, 2, 3, 8),
            };
            grid.Controls.Add(note);
            grid.SetColumnSpan(note, 2);

            var close = new Button { Text = "Done", AutoSize = true, Anchor = AnchorStyles.Right };
            close.Click += (o, e) => Close();
            grid.Controls.Add(new Label { AutoSize = true });
            grid.Controls.Add(close);
            AcceptButton = close;

            Controls.Add(grid);
            ResumeLayout(false);
            PerformLayout();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        public void ShowSettings()
        {
            loginBox.Checked = SettingsStore.LaunchAtLogin;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        // ---------- Builders ----------

        private void Header(string text)
        {
            var l = new Label { Text = text, AutoSize = true, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Margin = new Padding(3, 10, 3, 6) };
            grid.Controls.Add(l);
            grid.SetColumnSpan(l, 2);
        }

        private Label RowLabel(string text) =>
            new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(3, 8, 10, 3) };

        private void Slider(string label, string lo, string hi, int min, int max, int value, Action<int> set)
        {
            var bar = new TrackBar
            {
                Minimum = min,
                Maximum = max,
                Value = Math.Max(min, Math.Min(max, value)),
                TickStyle = TickStyle.None,
                Width = 200,
                AutoSize = false,
                Height = 30,
            };
            bar.ValueChanged += (o, e) => { set(bar.Value); s.Sanitize(); changed(); };
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            row.Controls.Add(new Label { Text = lo, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 8, 0, 0) });
            row.Controls.Add(bar);
            row.Controls.Add(new Label { Text = hi, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 8, 3, 0) });
            grid.Controls.Add(RowLabel(label));
            grid.Controls.Add(row);
        }

        private void Choice(string label, string[] items, int selected, Action<int> set)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
            box.Items.AddRange(items);
            box.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, selected));
            box.SelectedIndexChanged += (o, e) => { set(box.SelectedIndex); s.Sanitize(); changed(); };
            grid.Controls.Add(RowLabel(label));
            grid.Controls.Add(box);
        }

        private CheckBox Check(string label, bool value, Action<bool> set)
        {
            var c = new CheckBox { Text = label, Checked = value, AutoSize = true, Margin = new Padding(3, 4, 3, 2) };
            c.CheckedChanged += (o, e) => { set(c.Checked); changed(); };
            grid.Controls.Add(new Label { AutoSize = true });
            grid.Controls.Add(c);
            return c;
        }

        private void TextRow(string label, string value, Action<string> set, bool secret)
        {
            var t = new TextBox { Text = value ?? "", Width = 280, UseSystemPasswordChar = secret };
            t.TextChanged += (o, e) => { set(t.Text); changed(); };
            t.Leave += (o, e) => { s.Sanitize(); changed(); };
            grid.Controls.Add(RowLabel(label));
            grid.Controls.Add(t);
        }
    }
}

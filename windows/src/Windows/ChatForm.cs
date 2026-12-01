using System;
using System.Drawing;
using System.Windows.Forms;
using OllyCore;

namespace OllyWin
{
    /// <summary>The "Talk to Olly" window: conversation history + a message box.</summary>
    internal sealed class ChatForm : Form
    {
        private readonly ChatEngine engine;
        private readonly RichTextBox transcript;
        private readonly TextBox input;
        private readonly Font boldFont;

        /// <summary>Text for Olly's speech bubble (status lines and replies).</summary>
        public event Action<string> Bubble;

        private static readonly Color OllyColor = Color.FromArgb(176, 76, 26);
        private static readonly Color YouColor = Color.FromArgb(51, 89, 153);

        public ChatForm(ChatEngine engine)
        {
            this.engine = engine;
            engine.Status += s => Bubble?.Invoke(s);

            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Talk to Olly 🦧";
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            StartPosition = FormStartPosition.Manual;
            ClientSize = new Size(400, 380);
            MinimumSize = new Size(300, 220);
            TopMost = true;
            ShowInTaskbar = false;
            Font = new Font("Segoe UI", 9.5f);

            transcript = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(255, 250, 242),
                Font = new Font("Segoe UI", 10f),
                DetectUrls = true,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                TabStop = false,
            };
            transcript.LinkClicked += (s, e) => OpenLink(e.LinkText);
            boldFont = new Font(transcript.Font, FontStyle.Bold);

            input = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 10.5f),
            };
            input.KeyDown += OnInputKeyDown;

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(8, 6, 8, 6) };
            bottom.Controls.Add(input);
            var spacer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 8, 8, 0) };
            spacer.Controls.Add(transcript);
            Controls.Add(spacer);
            Controls.Add(bottom);
            ResumeLayout(false);
            PerformLayout();

            Append("Olly", "Ook! Ask me anything: weather, places, money, words… or just chat 🧡");
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;   // keep the conversation; just hide
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        /// <summary>Opens the chat next to Olly (pixel position of his body, or null).</summary>
        public void ShowNear(Point? ollyScreenPx, int ollyHalfHeightPx)
        {
            if (ollyScreenPx.HasValue)
            {
                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                Point o = ollyScreenPx.Value;
                int x = o.X - Width / 2;
                int y = o.Y + ollyHalfHeightPx + 10;                       // below him
                if (y + Height > area.Bottom) y = o.Y - ollyHalfHeightPx - Height - 10;   // no room → above
                x = Math.Max(area.Left + 10, Math.Min(x, area.Right - Width - 10));
                y = Math.Max(area.Top + 10, Math.Min(y, area.Bottom - Height - 10));
                Location = new Point(x, y);
            }
            else if (!Visible)
            {
                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(area.Right - Width - 20, area.Bottom - Height - 20);
            }
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            input.Focus();
        }

        private async void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            e.Handled = true;
            string text = input.Text.Trim();
            if (text.Length == 0 || engine.Busy) return;
            input.Clear();
            Append("You", text);
            Bubble?.Invoke("🤔 …");
            ChatResult result;
            try
            {
                result = await engine.SendAsync(text);
            }
            catch (Exception ex)
            {
                Log.Write("Chat failed: " + ex);
                result = new ChatResult { Text = "Ook… something went wrong. 🙈", Ok = false };
            }
            if (IsDisposed) return;
            Append("Olly", result.Text);
            Bubble?.Invoke(ChatEngine.BubbleText(result.Text));
        }

        public void Append(string who, string text)
        {
            bool olly = who == "Olly";
            transcript.SelectionStart = transcript.TextLength;
            transcript.SelectionLength = 0;
            if (transcript.TextLength > 0) transcript.AppendText(Environment.NewLine + Environment.NewLine);
            transcript.SelectionStart = transcript.TextLength;
            transcript.SelectionFont = boldFont;
            transcript.SelectionColor = olly ? OllyColor : YouColor;
            transcript.AppendText(olly ? "🦧 Olly: " : "You: ");
            transcript.SelectionStart = transcript.TextLength;
            transcript.SelectionFont = transcript.Font;
            transcript.SelectionColor = Color.Black;
            transcript.AppendText(text ?? "");
            transcript.SelectionStart = transcript.TextLength;
            transcript.ScrollToCaret();
        }

        private static void OpenLink(string url)
        {
            try
            {
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception e)
            {
                Log.Write("Couldn't open link: " + e.Message);
            }
        }
    }
}

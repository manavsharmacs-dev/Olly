using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using OllyCore;

namespace OllyWin
{
    /// <summary>
    /// Runs Olly: the frame loop, mouse handling, drawing, tray menu, editing modes.
    /// Coordinates: the core uses y-up "points"; Windows uses y-down pixels on the
    /// primary screen. ToWorld/ToScreen convert between them.
    /// </summary>
    internal sealed class AppController : ApplicationContext
    {
        private const double Step = 1.0 / 60.0;

        private readonly OllySettings settings;
        private readonly World world = new World();
        private readonly OllyBody body;
        private readonly PoopManager poop;
        private readonly ChatEngine engine;

        private readonly LayeredWindow ollyWin = new LayeredWindow();
        private readonly LayeredWindow bubbleWin = new LayeredWindow();
        private readonly LayeredWindow sceneWin = new LayeredWindow();
        private readonly List<LayeredWindow> ballWins = new List<LayeredWindow>();
        private readonly List<LayeredWindow> splatWins = new List<LayeredWindow>();
        private readonly ChatForm chat;
        private readonly SettingsForm settingsForm;
        private readonly NotifyIcon tray;
        private readonly DesktopIconReader iconReader;
        private readonly SynchronizationContext ui;
        private static readonly uint OwnPid = (uint)Process.GetCurrentProcess().Id;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private readonly Stopwatch clock = Stopwatch.StartNew();

        private ToolStripMenuItem hideItem, spotsItem, onTopItem, grabSpotsItem;
        private EditOverlay editing;
        private bool hidden;

        // Screen metrics
        private double dpi = 1;
        private Rectangle primary;
        private Rectangle workArea;

        // Frame state
        private double lastTick;
        private double accumulator;
        private double lastScreenCheck;
        private double lastSave;
        private bool settingsDirty;
        private bool appliedOnTop;
        private int appliedInterval;
        private bool wasMouseDown;
        private double lastDownTime = -10;
        private Point lastDownPx;
        private Vec? pendingClick;
        private double pendingClickTime;
        private int errorCount;

        // Drawing caches
        private uint[] lastSprite;
        private double lastScale;
        private Point lastOllyPos = new Point(int.MinValue, int.MinValue);
        private Bitmap ollyBmp;
        private Bitmap bubbleBmp;
        private double bubbleHideAt;
        private Bitmap ballBase, splatBase;
        private double poopScale;
        private readonly Dictionary<int, Bitmap> ballRot = new Dictionary<int, Bitmap>();
        private readonly Dictionary<int, Bitmap> splatRot = new Dictionary<int, Bitmap>();
        private readonly Dictionary<LayeredWindow, string> poopWinState = new Dictionary<LayeredWindow, string>();
        private const int RotationBuckets = 24;
        private string lastIconsKey = "";

        public AppController()
        {
            settings = SettingsStore.Load();
            settings.Sanitize();
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpi = Math.Max(1.0, g.DpiX / 96.0);
            RefreshScreen();

            if (settings.RopeA.HasValue && settings.RopeB.HasValue) world.SetRope(settings.RopeA.Value, settings.RopeB.Value);
            world.SetSpots(settings.Spots);

            body = new OllyBody(settings);
            poop = new PoopManager(settings);
            engine = new ChatEngine(settings);
            body.Say += ShowBubble;
            body.Throw += (start, target) => poop.Launch(start, target);
            poop.Landed += hit => body.ReactToPoop(hit);

            chat = new ChatForm(engine);
            chat.Bubble += text => body.Speak(text);
            settingsForm = new SettingsForm(settings, OnSettingsChanged);
            tray = BuildTray();

            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            iconReader = new DesktopIconReader(ui, OnIcons) { Enabled = settings.GrabDesktopIcons };

            appliedOnTop = settings.AlwaysOnTop;
            foreach (LayeredWindow w in new[] { sceneWin, ollyWin, bubbleWin }) w.SetOnTop(appliedOnTop);
            RedrawScene();

            appliedInterval = settings.BatterySaver ? 33 : 15;
            timer.Interval = appliedInterval;
            timer.Tick += Tick;
            lastTick = clock.Elapsed.TotalSeconds;
            timer.Start();

            if (world.HasRope) body.Spawn(world, Now, "I'm back! 🧡");
            else BeginRopeSetup();

            if (!settings.Welcomed)
            {
                settings.Welcomed = true;
                SettingsStore.Save(settings);
                tray.ShowBalloonTip(10000, "Olly is here! 🦧",
                    "Right-click Olly's face in the system tray (bottom-right, maybe under ^) for chat, settings and more. Double-click Olly to talk!",
                    ToolTipIcon.Info);
            }
        }

        private double Now => clock.Elapsed.TotalSeconds;

        // ================= Coordinates =================

        /// <summary>Returns true if the screen layout changed.</summary>
        private bool RefreshScreen()
        {
            Screen s = Screen.PrimaryScreen;
            Rectangle b = s.Bounds, wa = s.WorkingArea;
            bool changed = b != primary || wa != workArea;
            primary = b;
            workArea = wa;
            double floorPx = primary.Bottom - workArea.Bottom;   // taskbar height when it's at the bottom
            world.SetScreen(new RectD(0, 0, primary.Width / dpi, primary.Height / dpi), Math.Max(0, floorPx) / dpi);
            return changed;
        }

        private Vec ToWorld(Point px) => new Vec((px.X - primary.X) / dpi, (primary.Bottom - px.Y) / dpi);
        private PointF ToScreen(Vec p) => new PointF((float)(primary.X + p.X * dpi), (float)(primary.Bottom - p.Y * dpi));
        private double Scale => settings.Size * dpi;     // screen pixels per sprite pixel

        // ================= Frame loop =================

        private void Tick(object sender, EventArgs e)
        {
            try
            {
                double now = Now;
                double elapsed = now - lastTick;
                lastTick = now;

                if (now - lastScreenCheck > 2)
                {
                    lastScreenCheck = now;
                    if (RefreshScreen()) RedrawScene();
                    if (editing == null && !hidden) ReassertZOrder();
                }
                if (settingsDirty && now - lastSave > 1)
                {
                    settingsDirty = false;
                    lastSave = now;
                    SettingsStore.Save(settings);
                }
                if (editing != null || hidden || !body.Spawned) return;

                Point cursorPx = Cursor.Position;
                Vec cursor = ToWorld(cursorPx);
                PollMouse(cursorPx, now);

                // A single click waits one double-click interval, in case it's a double-click.
                if (pendingClick.HasValue && now - pendingClickTime > DoubleClickSeconds)
                {
                    Vec p = pendingClick.Value;
                    pendingClick = null;
                    body.HandleClick(p, world, now);
                }

                bool allowGrab = !OverOwnWindow(cursorPx);
                if (allowGrab && !settings.AlwaysOnTop && !body.IsHeld && body.IsNear(cursor) && IsCovered(cursorPx))
                    allowGrab = false;

                // Fixed 60 Hz physics steps for stable swinging.
                accumulator = Math.Min(accumulator + elapsed, 3 * Step);
                int steps = 0;
                while (accumulator >= Step - 0.002 && steps < 3)
                {
                    body.Step(Step, cursor, world, now, allowGrab);
                    poop.Step(Step, cursor, world);
                    accumulator -= Step;
                    steps++;
                }
                if (steps > 0) Render(now);
            }
            catch (Exception ex)
            {
                if (errorCount++ < 20) Log.Write("Frame error: " + ex);
            }
        }

        private static double DoubleClickSeconds => Native.GetDoubleClickTime() / 1000.0;

        private void PollMouse(Point px, double now)
        {
            // GetAsyncKeyState reads the PHYSICAL button, so respect "swap mouse buttons".
            int vk = SystemInformation.MouseButtonsSwapped ? Native.VK_RBUTTON : Native.VK_LBUTTON;
            bool down = (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
            if (down && !wasMouseDown) OnMouseDown(px, now);
            wasMouseDown = down;
        }

        private void OnMouseDown(Point px, double now)
        {
            if (OverOwnWindow(px)) return;
            Size dbl = SystemInformation.DoubleClickSize;
            bool isDouble = now - lastDownTime <= DoubleClickSeconds &&
                            Math.Abs(px.X - lastDownPx.X) <= dbl.Width && Math.Abs(px.Y - lastDownPx.Y) <= dbl.Height;
            lastDownTime = isDouble ? -10 : now;   // a third click starts over
            lastDownPx = px;
            Vec p = ToWorld(px);

            if (isDouble)
            {
                pendingClick = null;
                bool onOlly = body.IsHeld || (body.Contains(p) && (settings.AlwaysOnTop || !IsCovered(px)));
                if (onOlly) OpenChatWithOlly();
                return;
            }
            // A single click only matters while he's carried (drop-off).
            if (body.IsHeld)
            {
                pendingClick = p;
                pendingClickTime = now;
            }
        }

        private bool OverOwnWindow(Point px)
        {
            foreach (Form f in new Form[] { chat, settingsForm })
                if (f.Visible && f.WindowState != FormWindowState.Minimized && Rectangle.Inflate(f.Bounds, 20, 20).Contains(px)) return true;
            return false;
        }

        /// <summary>Is an app window (not the desktop, not Olly) on top at this screen pixel?</summary>
        private static bool IsCovered(Point px)
        {
            IntPtr hwnd = Native.WindowFromPoint(new Native.POINT(px.X, px.Y));
            if (hwnd == IntPtr.Zero) return false;
            IntPtr root = Native.GetAncestor(hwnd, Native.GA_ROOT);
            if (root == IntPtr.Zero) root = hwnd;
            string cls = Native.ClassName(root);
            if (cls == "Progman" || cls == "WorkerW") return false;     // the desktop
            Native.GetWindowThreadProcessId(root, out uint pid);
            if (pid == OwnPid) return false;
            return true;
        }

        // ================= Drawing =================

        private void Render(double now)
        {
            double scale = Scale;
            PointF c = ToScreen(body.Pos);

            // Olly
            uint[] sprite = body.RenderSprite();
            int left = (int)Math.Round(c.X - OllySprite.OriginX * scale);
            int top = (int)Math.Round(c.Y - (OllySprite.Size - OllySprite.OriginY) * scale);
            if (lastSprite == null || scale != lastScale || !SameSprite(sprite, lastSprite))
            {
                Drawing.ScalePixels(sprite, OllySprite.Size, OllySprite.Size, scale, ref ollyBmp);
                ollyWin.SetContent(ollyBmp, left, top);
                lastSprite = sprite;
                lastScale = scale;
                lastOllyPos = new Point(left, top);
            }
            else if (left != lastOllyPos.X || top != lastOllyPos.Y)
            {
                ollyWin.MoveTo(left, top);
                lastOllyPos = new Point(left, top);
            }

            // Speech bubble follows him
            if (bubbleBmp != null)
            {
                if (now > bubbleHideAt)
                {
                    bubbleWin.HideWindow();
                    bubbleBmp.Dispose();
                    bubbleBmp = null;
                }
                else
                {
                    Point bp = BubblePosition(c, scale);
                    bubbleWin.MoveTo(bp.X, bp.Y);
                }
            }

            RenderPoop(scale);
        }

        private static bool SameSprite(uint[] a, uint[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private Point BubblePosition(PointF ollyPx, double scale)
        {
            int w = bubbleBmp.Width, h = bubbleBmp.Height;
            double headTop = ollyPx.Y - 22 * scale;
            double y = headTop - 8 * dpi - h;
            if (y < primary.Top + 30 * dpi) y = ollyPx.Y + 22 * scale;     // too close to the top → below him
            double x = ollyPx.X - w / 2.0;
            x = Math.Max(primary.Left + 8, Math.Min(x, primary.Right - w - 8));
            y = Math.Max(primary.Top + 4, Math.Min(y, primary.Bottom - h - 4));
            return new Point((int)Math.Round(x), (int)Math.Round(y));
        }

        private void ShowBubble(string text)
        {
            if (string.IsNullOrEmpty(text) || hidden) return;
            try
            {
                bubbleBmp?.Dispose();
                bubbleBmp = Drawing.Bubble(text, dpi);
                bubbleHideAt = Now + Math.Min(Math.Max(text.Length * 0.07 + 2.0, 2.5), 12);
                Point bp = BubblePosition(ToScreen(body.Pos), Scale);
                bubbleWin.SetContent(bubbleBmp, bp.X, bp.Y);
            }
            catch (Exception e)
            {
                Log.Write("Bubble error: " + e.Message);
            }
        }

        private void RenderPoop(double scale)
        {
            if (poopScale != scale || ballBase == null)
            {
                poopScale = scale;
                ballBase?.Dispose();
                splatBase?.Dispose();
                ballBase = null;
                splatBase = null;
                uint[] b = PoopSprite.Ball(out int bw, out int bh);
                Drawing.ScalePixels(b, bw, bh, scale, ref ballBase);
                uint[] s = PoopSprite.Splat(out int sw, out int sh);
                Drawing.ScalePixels(s, sw, sh, scale, ref splatBase);
                foreach (Bitmap bmp in ballRot.Values) bmp.Dispose();
                foreach (Bitmap bmp in splatRot.Values) bmp.Dispose();
                ballRot.Clear();
                splatRot.Clear();
                poopWinState.Clear();
            }

            Place(ballWins, poop.Balls.Count, i => poop.Balls[i].Pos, i => poop.Balls[i].Angle, i => 255, ballBase, ballRot);
            Place(splatWins, poop.Splats.Count, i => poop.Splats[i].Pos, i => poop.Splats[i].Angle,
                  i => (byte)Math.Round(255 * poop.Splats[i].Opacity), splatBase, splatRot);
        }

        private void Place(List<LayeredWindow> pool, int count, Func<int, Vec> pos, Func<int, double> angle,
                           Func<int, byte> opacity, Bitmap baseBmp, Dictionary<int, Bitmap> cache)
        {
            while (pool.Count < count)
            {
                var w = new LayeredWindow();
                w.SetOnTop(settings.AlwaysOnTop);
                pool.Add(w);
            }
            for (int i = 0; i < pool.Count; i++)
            {
                LayeredWindow w = pool[i];
                if (i >= count)
                {
                    w.HideWindow();
                    poopWinState.Remove(w);
                    continue;
                }
                double a = angle(i) % (2 * Math.PI);
                if (a < 0) a += 2 * Math.PI;
                int bucket = (int)Math.Round(a / (2 * Math.PI) * RotationBuckets) % RotationBuckets;
                if (!cache.TryGetValue(bucket, out Bitmap rotated))
                {
                    rotated = Drawing.Rotated(baseBmp, bucket * 2 * Math.PI / RotationBuckets);
                    cache[bucket] = rotated;
                }
                PointF c = ToScreen(pos(i));
                int x = (int)Math.Round(c.X - rotated.Width / 2.0), y = (int)Math.Round(c.Y - rotated.Height / 2.0);
                byte op = opacity(i);
                string state = bucket + ":" + op;
                if (!poopWinState.TryGetValue(w, out string prevState) || prevState != state || !w.Visible)
                {
                    w.SetContent(rotated, x, y, op);
                    poopWinState[w] = state;
                }
                else
                {
                    w.MoveTo(x, y);
                }
            }
        }

        /// <summary>Redraws the rope, hang spots and (optionally) green grab-spot lines.</summary>
        private void RedrawScene()
        {
            try
            {
                var rope = new List<PointF>();
                foreach (Vec p in world.RopePoints) rope.Add(ToScreen(p));
                List<PointF[]> spots = ScreenSpots();
                var debug = new List<PointF[]>();
                if (settings.ShowGrabSpots)
                    foreach (Segment s in world.AllSegments()) debug.Add(new[] { ToScreen(s.A), ToScreen(s.B) });
                Bitmap bmp = Drawing.Scene(rope, spots, debug, dpi, out Point origin);
                if (bmp == null) { sceneWin.HideWindow(); return; }
                using (bmp)
                {
                    if (!hidden) sceneWin.SetContent(bmp, origin.X, origin.Y);
                }
            }
            catch (Exception e)
            {
                Log.Write("Scene error: " + e.Message);
            }
        }

        private List<PointF[]> ScreenSpots()
        {
            var list = new List<PointF[]>();
            foreach (Spot s in world.Spots) list.Add(new[] { ToScreen(s.A), ToScreen(s.B) });
            return list;
        }

        private IEnumerable<LayeredWindow> AllLayered()
        {
            yield return sceneWin;
            yield return ollyWin;
            yield return bubbleWin;
            foreach (LayeredWindow w in ballWins) yield return w;
            foreach (LayeredWindow w in splatWins) yield return w;
        }

        private void ReassertZOrder()
        {
            foreach (LayeredWindow w in AllLayered()) w.ReassertZOrder();
        }

        // ================= Desktop icons =================

        private void OnIcons(List<IconBox> boxes)
        {
            var icons = new List<DesktopIcon>();
            if (settings.GrabDesktopIcons)
            {
                foreach (IconBox b in boxes)
                {
                    icons.Add(new DesktopIcon
                    {
                        Id = b.Id,
                        Bounds = new RectD((b.Left - primary.X) / dpi, (primary.Bottom - b.Bottom) / dpi,
                                           (b.Right - b.Left) / dpi, (b.Bottom - b.Top) / dpi),
                    });
                }
            }
            world.SetIcons(icons);

            if (settings.ShowGrabSpots)
            {
                var key = new System.Text.StringBuilder();
                foreach (IconBox b in boxes) key.Append(b.Left).Append(',').Append(b.Top).Append(';');
                if (key.ToString() != lastIconsKey)
                {
                    lastIconsKey = key.ToString();
                    RedrawScene();
                }
            }
        }

        // ================= Settings =================

        private void OnSettingsChanged()
        {
            settingsDirty = true;
            if (settings.AlwaysOnTop != appliedOnTop)
            {
                appliedOnTop = settings.AlwaysOnTop;
                foreach (LayeredWindow w in AllLayered()) w.SetOnTop(appliedOnTop);
            }
            int interval = settings.BatterySaver ? 33 : 15;
            if (interval != appliedInterval)
            {
                appliedInterval = interval;
                timer.Interval = interval;
            }
            if (iconReader.Enabled != settings.GrabDesktopIcons)
            {
                iconReader.Enabled = settings.GrabDesktopIcons;
                if (!settings.GrabDesktopIcons) world.SetIcons(new DesktopIcon[0]);
            }
            lastIconsKey = "";
            RedrawScene();
            UpdateMenu();
        }

        // ================= Tray menu =================

        private NotifyIcon BuildTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Talk to Olly…", null, (s, e) => OpenChatWithOlly());
            menu.Items.Add("Settings…", null, (s, e) => settingsForm.ShowSettings());
            menu.Items.Add("Throw Poop! 💩", null, (s, e) => body.ThrowNow());
            hideItem = new ToolStripMenuItem("Hide Olly", null, (s, e) => ToggleHidden());
            menu.Items.Add(hideItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Back to Rope", null, (s, e) => BackToRope());
            menu.Items.Add("Re-hang Rope…", null, (s, e) => BeginRopeSetup());
            spotsItem = new ToolStripMenuItem("Add Hang Spots…", null, (s, e) => ToggleSpotEditing());
            menu.Items.Add(spotsItem);
            menu.Items.Add("Clear Hang Spots", null, (s, e) => ClearSpots());
            menu.Items.Add(new ToolStripSeparator());
            onTopItem = new ToolStripMenuItem("Keep Olly on Top of Windows", null, (s, e) => { settings.AlwaysOnTop = !settings.AlwaysOnTop; OnSettingsChanged(); });
            menu.Items.Add(onTopItem);
            grabSpotsItem = new ToolStripMenuItem("Show Grab Spots", null, (s, e) => { settings.ShowGrabSpots = !settings.ShowGrabSpots; OnSettingsChanged(); });
            menu.Items.Add(grabSpotsItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit Olly", null, (s, e) => Quit());
            menu.Opening += (s, e) => UpdateMenu();

            var icon = new NotifyIcon
            {
                Icon = Drawing.TrayIcon(),
                Text = "Olly 🦧",
                ContextMenuStrip = menu,
                Visible = true,
            };
            icon.DoubleClick += (s, e) => OpenChatWithOlly();
            UpdateMenuItems();
            return icon;
        }

        private void UpdateMenu() => UpdateMenuItems();

        private void UpdateMenuItems()
        {
            if (hideItem == null) return;
            hideItem.Text = hidden ? "Show Olly" : "Hide Olly";
            spotsItem.Text = editing != null && editing.Mode == EditOverlay.EditMode.Spots ? "Done Adding Hang Spots" : "Add Hang Spots…";
            onTopItem.Checked = settings.AlwaysOnTop;
            grabSpotsItem.Checked = settings.ShowGrabSpots;
        }

        private void OpenChatWithOlly()
        {
            Point? at = null;
            if (body.Spawned && !hidden)
            {
                body.SettleForChat(world, Now);
                PointF c = ToScreen(body.Pos);
                at = Point.Round(c);
            }
            chat.ShowNear(at, (int)Math.Round(22 * Scale));
        }

        private void BackToRope()
        {
            if (!world.HasRope) { BeginRopeSetup(); return; }
            if (hidden) ToggleHidden();
            body.Spawn(world, Now, "Back up I go!");
        }

        private void ToggleHidden()
        {
            hidden = !hidden;
            if (hidden)
            {
                foreach (LayeredWindow w in AllLayered()) w.HideWindow();
                bubbleBmp?.Dispose();
                bubbleBmp = null;
                poopWinState.Clear();
            }
            else
            {
                lastSprite = null;           // force a redraw
                poopWinState.Clear();
                accumulator = 0;
                lastTick = Now;
                RedrawScene();
            }
            UpdateMenuItems();
        }

        private void ClearSpots()
        {
            world.ClearSpots();
            settings.Spots = new List<Spot>();
            settingsDirty = true;
            RedrawScene();
            body.Speak("All my hang spots are gone! 🙈");
        }

        // ================= Editing (rope / hang spots) =================

        private void BeginRopeSetup()
        {
            if (editing != null)
            {
                if (editing.Mode == EditOverlay.EditMode.Rope) { editing.Activate(); return; }
                EndEditing();
            }
            if (hidden) ToggleHidden();
            bubbleWin.HideWindow();
            editing = new EditOverlay(EditOverlay.EditMode.Rope, primary, dpi, world.HasRope);
            editing.RopeDrawn += (a, b) =>
            {
                world.SetRope(ToWorld(a), ToWorld(b));
                settings.RopeA = world.RopeA;
                settings.RopeB = world.RopeB;
                SettingsStore.Save(settings);
                RedrawScene();
                body.Spawn(world, Now);
                Defer(EndEditing);       // don't close the overlay from inside its own mouse event
            };
            editing.Done += () => Defer(EndEditing);
            editing.Show();
            UpdateMenuItems();
        }

        private void ToggleSpotEditing()
        {
            if (editing != null && editing.Mode == EditOverlay.EditMode.Spots) { EndEditing(); return; }
            if (editing != null) return;    // finish the rope first
            if (hidden) ToggleHidden();
            editing = new EditOverlay(EditOverlay.EditMode.Spots, primary, dpi, true);
            editing.SpotEdited += (a, b) =>
            {
                Vec wa = ToWorld(a), wb = ToWorld(b);
                if (a == b)
                {
                    if (!world.RemoveSpot(wa, 18)) world.AddSpot(wa, wa);   // click: toggle a peg
                }
                else
                {
                    world.AddSpot(wa, wb);                                  // drag: branch
                }
                settings.Spots = new List<Spot>(world.Spots);
                settingsDirty = true;
                RedrawScene();
                editing?.SetSpots(ScreenSpots());
            };
            editing.Done += () => Defer(EndEditing);
            editing.SetSpots(ScreenSpots());
            editing.Show();
            UpdateMenuItems();
        }

        private void Defer(Action action) => ui.Post(_ => action(), null);

        private void EndEditing()
        {
            EditOverlay e = editing;
            editing = null;
            if (e != null)
            {
                e.Close();
                e.Dispose();
            }
            accumulator = 0;
            lastTick = Now;
            ReassertZOrder();
            UpdateMenuItems();
        }

        // ================= Quit =================

        private void Quit()
        {
            try
            {
                timer.Stop();
                SettingsStore.Save(settings);
                iconReader.Dispose();
                tray.Visible = false;
                tray.Dispose();
            }
            catch (Exception e)
            {
                Log.Write("Quit error: " + e.Message);
            }
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                iconReader.Dispose();
                tray.Visible = false;
                tray.Dispose();
                foreach (LayeredWindow w in AllLayered()) w.Dispose();
                chat.Dispose();
                settingsForm.Dispose();
                ollyBmp?.Dispose();
                bubbleBmp?.Dispose();
                ballBase?.Dispose();
                splatBase?.Dispose();
                foreach (Bitmap b in ballRot.Values) b.Dispose();
                foreach (Bitmap b in splatRot.Values) b.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

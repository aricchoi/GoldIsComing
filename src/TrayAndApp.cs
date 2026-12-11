using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace GoldIsComing
{
    internal sealed class TrayAndApp : ApplicationContext
    {
        private const int BurstKey = 1;
        private const int SummonKey = 2;
        private const int ExitKey = 3;
        private readonly bool[] hotkeys = new bool[4];
        private readonly bool[] shortcutDown = new bool[4];
        private static readonly char[] ShortcutKeys = { '\0', 'G', 'S', 'Q' };
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly string smokePath;
        private readonly AssetStore assets;
        private readonly AudioEngine audio;
        private readonly PhysicsWorld world;
        private readonly Renderer renderer;
        private readonly OverlayWindow overlay;
        private readonly Timer timer;
        private readonly NotifyIcon tray;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripMenuItem[] levels = new ToolStripMenuItem[3];
        private ToolStripMenuItem cat;
        private ToolStripMenuItem caishen;
        private ToolStripMenuItem lanterns;
        private ToolStripMenuItem sounds;
        private SmokeFixture smokeBack;
        private SmokeFixture smokeFront;
        private bool timerResolution;
        private bool shuttingDown;
        private bool disposed;
        private bool passesClicks = true;
        private bool allowTargets;
        private bool foreignButton;
        private bool buttonWasDown;
        private bool smokePlanted;
        private bool smokeBurst;
        private double lastScan = -1;
        private double lastFrame;
        private double frameLimit;
        private double renderStarted;
        private int frameCount;

        internal Exception Failure { get; private set; }

        internal TrayAndApp(string smokePath)
        {
            this.smokePath = smokePath;
            try
            {
                bool smoke = smokePath != null;
                assets = new AssetStore();
                audio = new AudioEngine(assets.Audio);
                world = new PhysicsWorld(audio, smoke);
                renderer = new Renderer(assets);
                if (smoke)
                    MakeSmokeFixtures();

                overlay = new OverlayWindow(this);
                for (int id = BurstKey; id <= ExitKey; id++)
                {
                    hotkeys[id] = NativeWin32.RegisterShortcut(overlay.Handle, id, ShortcutKeys[id]);
                    shortcutDown[id] = NativeWin32.ControlAltOnly() && NativeWin32.KeyDown(ShortcutKeys[id]);
                }

                menu = new ContextMenuStrip();
                menu.ShowImageMargin = false;
                menu.ShowCheckMargin = true;
                PopulateMenu();
                tray = new NotifyIcon();
                tray.Icon = assets.TrayIcon;
                tray.Text = "工位暴富雨 · GoldIsComing";
                tray.ContextMenuStrip = menu;
                tray.Visible = true;
                tray.DoubleClick += delegate { world.Burst(); };

                world.Synchronize(NativeWin32.ScanWindows(overlay.Handle), .04);
                renderer.Draw(overlay.Handle, world);
                NativeWin32.ShowOverlay(overlay.Handle);
                timerResolution = NativeWin32.timeBeginPeriod(1) == 0;
                timer = new Timer();
                timer.Interval = 4;
                timer.Tick += Tick;
                renderStarted = clock.Elapsed.TotalSeconds;
                lastFrame = renderStarted;
                frameLimit = lastFrame;
                timer.Start();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void PopulateMenu()
        {
            string[] names = { "微财", "暴富", "财神附体" };
            ToolStripMenuItem rain = new ToolStripMenuItem("雨量");
            for (int i = 0; i < names.Length; i++)
            {
                RainLevel selected = (RainLevel)i;
                levels[i] = Item(names[i], delegate { world.Level = selected; SyncMenu(); });
                rain.DropDownItems.Add(levels[i]);
            }
            menu.Items.Add(rain);
            ToolStripMenuItem guardians = new ToolStripMenuItem("守护小神");
            cat = Item("胖招财猫", delegate { world.Caishen = false; SyncMenu(); });
            caishen = Item("Q 版小财神", delegate { world.Caishen = true; SyncMenu(); });
            guardians.DropDownItems.Add(cat);
            guardians.DropDownItems.Add(caishen);
            menu.Items.Add(guardians);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(ShortcutItem("召唤一只小神", "Ctrl+Alt+S", SummonKey, Summon));
            menu.Items.Add(ShortcutItem("一键暴富雨", "Ctrl+Alt+G", BurstKey, world.Burst));
            lanterns = Item("窗口红灯笼", delegate { world.Lanterns = !world.Lanterns; SyncMenu(); });
            sounds = Item("音效", delegate { audio.Muted = !audio.Muted; SyncMenu(); });
            menu.Items.Add(lanterns);
            menu.Items.Add(sounds);
            menu.Items.Add(Item("清空桌面", Clear));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(ShortcutItem("退出", "Ctrl+Alt+Q", ExitKey, Stop));
            menu.Opening += delegate
            {
                // A native menu must keep ordinary mouse ownership while open.
                allowTargets = false;
                ReleaseGrab(false);
                SetClickThrough(true);
                SyncMenu();
            };
            SyncMenu();
        }

        private static ToolStripMenuItem Item(string label, Action action)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(label);
            item.Click += delegate { action(); };
            return item;
        }

        private ToolStripMenuItem ShortcutItem(string label, string keys, int id, Action action)
        {
            ToolStripMenuItem item = Item(label, action);
            item.ShortcutKeyDisplayString = hotkeys[id] ? keys : keys + "（兼容检测）";
            return item;
        }

        private void SyncMenu()
        {
            for (int i = 0; i < levels.Length; i++)
                levels[i].Checked = i == (int)world.Level;
            cat.Checked = !world.Caishen;
            caishen.Checked = world.Caishen;
            lanterns.Checked = world.Lanterns;
            sounds.Checked = !audio.Muted;
        }

        private void Tick(object sender, EventArgs unused)
        {
            if (shuttingDown)
                return;
            try
            {
                double now = clock.Elapsed.TotalSeconds;
                if (smokePath == null)
                    CheckShortcutFallbacks();
                if (shuttingDown)
                    return;
                // Run at most one frame per 16.67 ms. Retain the phase through timer jitter.
                if (now < frameLimit - .001)
                    return;
                frameLimit += 1.0 / 60;
                if (frameLimit < now - .014)
                    frameLimit = now + 1.0 / 60;
                double elapsed = now - lastFrame;
                lastFrame = now;
                if (lastScan < 0 || now - lastScan >= .032)
                {
                    world.Synchronize(NativeWin32.ScanWindows(overlay.Handle), lastScan < 0 ? .04 : now - lastScan);
                    lastScan = now;
                }
                Point cursor = NativeWin32.CursorPosition();
                bool isDown = NativeWin32.LeftButtonDown();
                if (isDown && world.HeldBall == null &&
                    (!buttonWasDown || NativeWin32.HasForeignCapture(overlay.Handle)))
                {
                    GoldBall pressedBall;
                    Guardian pressedGuardian;
                    foreignButton = passesClicks || NativeWin32.HasForeignCapture(overlay.Handle) ||
                        !renderer.Hit(world, cursor, out pressedBall, out pressedGuardian);
                }
                if (!isDown)
                {
                    foreignButton = false;
                    if (world.HeldBall != null)
                        ReleaseGrab(true);
                }
                buttonWasDown = isDown;
                bool menuOpen = menu.Visible;
                allowTargets = smokePath == null && !menuOpen && !foreignButton;
                world.Step((float)elapsed, cursor, smokePath == null && !menuOpen && !foreignButton);

                if (world.HeldBall == null && NativeWin32.MouseCapture() == overlay.Handle)
                    NativeWin32.ReleaseCapture();
                GoldBall ball;
                Guardian guardian;
                bool wantsPointer = world.HeldBall != null ||
                    (allowTargets && renderer.Hit(world, cursor, out ball, out guardian));
                SetClickThrough(!wantsPointer);
                double activeSeconds = now - renderStarted;
                RunSmokeSteps(activeSeconds);
                renderer.Draw(overlay.Handle, world);
                frameCount++;
                if (smokePath != null && activeSeconds >= 4.0)
                    FinishSmoke(activeSeconds);
            }
            catch (Exception error)
            {
                Failure = error;
                Stop();
            }
        }

        private void SetClickThrough(bool value)
        {
            if (passesClicks == value)
                return;
            NativeWin32.SetClickThrough(overlay.Handle, value);
            passesClicks = value;
        }

        private void Summon() { world.SummonAtCursor(NativeWin32.CursorPosition()); }

        private void Clear()
        {
            ReleaseGrab(false);
            world.Clear();
        }

        internal IntPtr HitTest()
        {
            if (world.HeldBall != null)
                return new IntPtr(NativeWin32.HtClient);
            GoldBall ball;
            Guardian guardian;
            return new IntPtr(allowTargets && renderer.Hit(world, NativeWin32.CursorPosition(), out ball, out guardian)
                ? NativeWin32.HtClient : NativeWin32.HtTransparent);
        }

        internal void BeginClick()
        {
            GoldBall ball;
            Guardian guardian;
            Point cursor = NativeWin32.CursorPosition();
            if (!allowTargets || !renderer.Hit(world, cursor, out ball, out guardian))
                return;
            foreignButton = false;
            buttonWasDown = true;
            if (ball != null)
            {
                world.Grab(ball, cursor);
                NativeWin32.SetCapture(overlay.Handle);
            }
            else if (guardian != null)
                world.Wave(guardian);
        }

        internal void ReleaseGrab(bool toss)
        {
            if (world.HeldBall != null)
                world.Release(NativeWin32.CursorPosition(), toss);
            if (overlay != null && NativeWin32.MouseCapture() == overlay.Handle)
                NativeWin32.ReleaseCapture();
        }

        internal void DisplayChanged()
        {
            lastScan = -1;
        }

        internal void Hotkey(int id)
        {
            if (shuttingDown)
                return;
            switch (id)
            {
                case BurstKey: world.Burst(); break;
                case SummonKey: Summon(); break;
                case ExitKey: Stop(); break;
            }
        }

        private void CheckShortcutFallbacks()
        {
            if (hotkeys[BurstKey] && hotkeys[SummonKey] && hotkeys[ExitKey])
                return;
            bool modifiers = NativeWin32.ControlAltOnly();
            for (int id = BurstKey; id <= ExitKey; id++)
            {
                if (hotkeys[id])
                    continue;
                // Poll only the exact registered chord on conflict, without a hook
                // or intercepting the registered application's delivery.
                bool down = modifiers && NativeWin32.KeyDown(ShortcutKeys[id]);
                bool fire = down && !shortcutDown[id];
                shortcutDown[id] = down;
                if (fire)
                    Hotkey(id);
            }
        }

        private void RunSmokeSteps(double now)
        {
            if (smokePath == null)
                return;
            if (!smokePlanted && now >= .30)
                smokePlanted = world.PlantSmokeFixture(smokeBack.Handle);
            if (!smokeBurst && now >= 1.32)
            {
                world.Burst();
                smokeBurst = true;
            }
        }

        private void MakeSmokeFixtures()
        {
            Rectangle screen = Screen.PrimaryScreen.WorkingArea;
            int w = Math.Min(740, Math.Max(290, (int)(screen.Width * .50)));
            int h = Math.Min(360, Math.Max(165, (int)(screen.Height * .31)));
            int x = screen.Left + (int)(screen.Width * .15);
            int y = screen.Top + (int)(screen.Height * .42);
            smokeBack = new SmokeFixture("GoldIsComing | DWM ledge smoke check",
                new Rectangle(x, y, w, h));
            smokeFront = new SmokeFixture("GoldIsComing | foreground mask check",
                new Rectangle(x + w * 3 / 4, y - 42, Math.Max(210, w / 2), h * 2 / 3));
            smokeBack.Show();
            smokeFront.Show();
        }

        private void FinishSmoke(double activeSeconds)
        {
            Rectangle realBounds;
            Rectangle frontBounds;
            if (!smokePlanted || !smokeBurst || frameCount < 38 || world.Drops.Count < 20 ||
                !NativeWin32.TryFrameBounds(smokeBack.Handle, out realBounds) ||
                !NativeWin32.TryFrameBounds(smokeFront.Handle, out frontBounds))
                throw new InvalidOperationException("Smoke fixture, frame count or rendered rain did not pass.");

            bool sawMask = false;
            bool sawPile = false;
            foreach (GoldPile pile in world.Piles)
            {
                if (pile.Surface.Handle != smokeBack.Handle || pile.Top != realBounds.Top)
                    continue;
                for (int i = 0; i < pile.Occ.Length; i++)
                {
                    if (frontBounds.Contains((int)pile.Center(i), pile.Top))
                        sawMask |= pile.Occ[i];
                    sawPile |= !pile.Occ[i] && pile.Heights[i] >= 5;
                }
            }
            bool grounded = false;
            foreach (Guardian guardian in world.Guardians)
                grounded |= !guardian.Airborne && guardian.Support != null &&
                    guardian.Support.Surface.Handle == smokeBack.Handle && guardian.Y == realBounds.Top;
            if (!sawMask || !sawPile || !grounded)
                throw new InvalidOperationException("Smoke occlusion, visible pile or exact guardian baseline did not pass.");

            renderer.SavePng(smokePath);
            Console.WriteLine("Smoke: {0} frames / {1:F2}s ({2:F1} fps), {3} live drops, DWM top={4}, front mask verified, guardian grounded, audio device={5}.",
                frameCount, activeSeconds, frameCount / activeSeconds, world.Drops.Count, realBounds.Top, audio.Available);
            Console.WriteLine("Shortcuts G/S/Q: {0}/{1}/{2}.", ShortcutMode(BurstKey), ShortcutMode(SummonKey), ShortcutMode(ExitKey));
            Stop();
        }

        private string ShortcutMode(int id)
        {
            return hotkeys[id] ? "registered" : "exact-chord fallback";
        }

        private void Stop()
        {
            if (shuttingDown)
                return;
            shuttingDown = true;
            if (timer != null)
                timer.Stop();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                shuttingDown = true;
                if (timer != null)
                {
                    timer.Stop();
                    timer.Dispose();
                }
                if (overlay != null)
                {
                    ReleaseGrab(false);
                    for (int id = BurstKey; id <= ExitKey; id++)
                        if (hotkeys[id])
                            NativeWin32.UnregisterHotKey(overlay.Handle, id);
                    overlay.DestroyHandle();
                }
                if (tray != null)
                {
                    tray.Visible = false;
                    tray.Dispose();
                }
                if (menu != null)
                    menu.Dispose();
                if (smokeFront != null)
                    smokeFront.Dispose();
                if (smokeBack != null)
                    smokeBack.Dispose();
                if (renderer != null)
                    renderer.Dispose();
                if (audio != null)
                    audio.Dispose();
                if (assets != null)
                    assets.Dispose();
                if (timerResolution)
                    NativeWin32.timeEndPeriod(1);
            }
            base.Dispose(disposing);
        }

        private sealed class SmokeFixture : Form
        {
            internal SmokeFixture(string title, Rectangle bounds)
            {
                Text = title;
                StartPosition = FormStartPosition.Manual;
                Bounds = bounds;
                TopMost = true;
                BackColor = Color.FromArgb(243, 245, 248);
                ShowInTaskbar = false;
                MinimizeBox = false;
                MaximizeBox = false;
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams style = base.CreateParams;
                    style.ExStyle = (style.ExStyle | NativeWin32.ExNoActivate) & ~NativeWin32.ExToolWindow;
                    return style;
                }
            }
        }

        private sealed class OverlayWindow : NativeWindow
        {
            private readonly TrayAndApp app;

            internal OverlayWindow(TrayAndApp app)
            {
                this.app = app;
                Rectangle bounds = NativeWin32.VirtualDesktop();
                CreateParams style = new CreateParams();
                style.Caption = "GoldIsComing overlay";
                style.Style = unchecked((int)0x80000000); // WS_POPUP
                style.ExStyle = NativeWin32.ExLayered | NativeWin32.ExToolWindow | NativeWin32.ExTopmost |
                    NativeWin32.ExTransparent | NativeWin32.ExNoActivate;
                style.X = bounds.X;
                style.Y = bounds.Y;
                style.Width = bounds.Width;
                style.Height = bounds.Height;
                CreateHandle(style);
            }

            protected override void WndProc(ref Message message)
            {
                switch (message.Msg)
                {
                    case NativeWin32.WmNcHitTest:
                        message.Result = app.HitTest();
                        return;
                    case NativeWin32.WmMouseActivate:
                        message.Result = new IntPtr(NativeWin32.MaNoActivate);
                        return;
                    case 0x0010: // WM_CLOSE
                        app.Stop();
                        return;
                    case NativeWin32.WmHotkey:
                        app.Hotkey(message.WParam.ToInt32());
                        return;
                    case NativeWin32.WmLButtonDown:
                        app.BeginClick();
                        return;
                    case NativeWin32.WmLButtonUp:
                        app.ReleaseGrab(true);
                        return;
                    case NativeWin32.WmCaptureChanged:
                    case NativeWin32.WmCancelMode:
                        app.ReleaseGrab(false);
                        break;
                    case NativeWin32.WmDisplayChange:
                    case NativeWin32.WmDpiChanged:
                        app.DisplayChanged();
                        break;
                }
                base.WndProc(ref message);
            }
        }
    }
}


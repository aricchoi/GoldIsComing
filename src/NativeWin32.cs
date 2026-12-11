using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace GoldIsComing
{
    internal sealed class WindowSurface
    {
        internal readonly IntPtr Handle;
        internal readonly uint ProcessId;
        internal readonly Rectangle Bounds;
        internal readonly bool Taskbar;
        internal readonly Rectangle[] Cover;

        internal WindowSurface(IntPtr handle, uint processId, Rectangle bounds, bool taskbar, Rectangle[] cover)
        {
            Handle = handle;
            ProcessId = processId;
            Bounds = bounds;
            Taskbar = taskbar;
            Cover = cover;
        }

        internal bool IsCovered(float x, float y)
        {
            foreach (Rectangle rect in Cover)
            {
                if (x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom)
                    return true;
            }
            return false;
        }
    }

    internal sealed class DesktopSnapshot
    {
        internal readonly Rectangle Bounds;
        internal readonly List<WindowSurface> Surfaces = new List<WindowSurface>();
        internal readonly List<Rectangle> Fullscreen = new List<Rectangle>();

        internal DesktopSnapshot(Rectangle bounds)
        {
            Bounds = bounds;
        }
    }

    internal static class NativeWin32
    {
        internal const int ExTransparent = 0x20;
        internal const int ExToolWindow = 0x80;
        internal const int ExTopmost = 0x8;
        internal const int ExLayered = 0x80000;
        internal const int ExNoActivate = 0x08000000;

        internal const int WmHotkey = 0x0312;
        internal const int WmNcHitTest = 0x0084;
        internal const int WmMouseActivate = 0x0021;
        internal const int WmLButtonDown = 0x0201;
        internal const int WmLButtonUp = 0x0202;
        internal const int WmCaptureChanged = 0x0215;
        internal const int WmCancelMode = 0x001F;
        internal const int WmDisplayChange = 0x007E;
        internal const int WmDpiChanged = 0x02E0;
        internal const int HtTransparent = -1;
        internal const int HtClient = 1;
        internal const int MaNoActivate = 3;

        private const int GwlExStyle = -20;
        private const int ExtendedFrameBounds = 9;
        private const int Cloaked = 14;
        private const uint UlwAlpha = 2;
        private const uint HotkeyModifiers = 0x4003; // MOD_NOREPEAT | MOD_CONTROL | MOD_ALT
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoSize = 0x0001;

        internal static void EnablePhysicalPixels()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                    return;
            }
            catch (EntryPointNotFoundException)
            {
                // Early Windows 10 builds use the legacy awareness API.
            }
            SetProcessDPIAware();
        }

        internal static Rectangle VirtualDesktop()
        {
            return new Rectangle(GetSystemMetrics(76), GetSystemMetrics(77),
                Math.Max(1, GetSystemMetrics(78)), Math.Max(1, GetSystemMetrics(79)));
        }

        internal static bool RegisterShortcut(IntPtr hwnd, int id, uint key)
        {
            return RegisterHotKey(hwnd, id, HotkeyModifiers, key);
        }

        internal static void RaiseOverlay(IntPtr hwnd)
        {
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, SwpNoActivate | SwpNoMove | SwpNoSize);
        }

        internal static void ShowOverlay(IntPtr hwnd)
        {
            ShowWindow(hwnd, 4); // SW_SHOWNOACTIVATE
            RaiseOverlay(hwnd);
        }

        internal static void SetClickThrough(IntPtr hwnd, bool enabled)
        {
            int previous = GetWindowLong(hwnd, GwlExStyle);
            int next = enabled ? previous | ExTransparent : previous & ~ExTransparent;
            if (next != previous)
                SetWindowLong(hwnd, GwlExStyle, next);
        }

        internal static Point CursorPosition()
        {
            WinPoint point;
            return GetCursorPos(out point) ? new Point(point.X, point.Y) : Point.Empty;
        }

        internal static bool LeftButtonDown()
        {
            return KeyDown(1);
        }

        internal static bool ControlAltOnly()
        {
            return KeyDown(0x11) && KeyDown(0x12) && !KeyDown(0x10) && !KeyDown(0x5B) && !KeyDown(0x5C);
        }

        internal static bool KeyDown(int key)
        {
            return (GetAsyncKeyState(key) & 0x8000) != 0;
        }

        internal static bool HasForeignCapture(IntPtr overlay)
        {
            GuiThreadInfo info = new GuiThreadInfo();
            info.Size = Marshal.SizeOf(typeof(GuiThreadInfo));
            return GetGUIThreadInfo(0, ref info) && info.Capture != IntPtr.Zero && info.Capture != overlay;
        }

        internal static IntPtr MouseCapture()
        {
            return GetCapture();
        }

        internal static bool TryFrameBounds(IntPtr hwnd, out Rectangle bounds)
        {
            WinRect raw;
            if (DwmFrame(hwnd, ExtendedFrameBounds, out raw, 16) == 0)
            {
                bounds = raw.ToRectangle();
                return bounds.Width > 0 && bounds.Height > 0;
            }
            bounds = Rectangle.Empty;
            return false;
        }

        internal static DesktopSnapshot ScanWindows(IntPtr overlay)
        {
            Rectangle desktop = VirtualDesktop();
            DesktopSnapshot snapshot = new DesktopSnapshot(desktop);
            List<Rectangle> above = new List<Rectangle>();
            StringBuilder className = new StringBuilder(128);
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            // EnumWindows visits the top-level Z stack from foreground to background.
            EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
            {
                if (hwnd == overlay || !IsWindowVisible(hwnd) || IsIconic(hwnd))
                    return true;

                int cloaked;
                if (DwmInt(hwnd, Cloaked, out cloaked, 4) == 0 && cloaked != 0)
                    return true;
                className.Length = 0;
                GetClassName(hwnd, className, className.Capacity);
                string name = className.ToString();
                if (name == "Progman" || name == "WorkerW" || name == "Shell_DesktopWnd")
                    return true;

                bool task = hwnd == taskbar || name == "Shell_SecondaryTrayWnd";
                int style = GetWindowLong(hwnd, GwlExStyle);
                if (!task && ((style & ExTransparent) != 0 || !IsOpaque(hwnd, style)))
                    return true;

                Rectangle bounds;
                if (!TryFrameBounds(hwnd, out bounds))
                {
                    WinRect raw;
                    if (!task || !GetWindowRect(hwnd, out raw))
                        return true;
                    bounds = raw.ToRectangle();
                }
                if (!bounds.IntersectsWith(desktop))
                    return true;
                if (!task && CoversMonitor(hwnd, bounds))
                {
                    AddVisibleFullscreen(snapshot.Fullscreen, Rectangle.Intersect(bounds, desktop), above);
                    above.Add(bounds);
                    return true;
                }

                // Popup tools may obscure a ledge while never being a surface for loot.
                bool ledge = task ? bounds.Width > bounds.Height : (style & ExToolWindow) == 0;
                if (ledge && bounds.Width >= 32 && bounds.Height >= 22 &&
                    HasLedgeClearance(hwnd, bounds, desktop, task))
                {
                    uint processId;
                    GetWindowThreadProcessId(hwnd, out processId);
                    snapshot.Surfaces.Add(new WindowSurface(hwnd, processId, bounds, task, above.ToArray()));
                }
                above.Add(bounds);
                return true;
            }, IntPtr.Zero);
            return snapshot;
        }

        private static bool IsOpaque(IntPtr hwnd, int style)
        {
            if ((style & ExLayered) == 0)
                return true;
            uint color;
            uint flags;
            byte alpha;
            // A layered window without a constant opacity may have transparent pixels.
            return GetLayeredWindowAttributes(hwnd, out color, out alpha, out flags) &&
                (flags & 1) == 0 && ((flags & 2) == 0 || alpha == 255);
        }

        private static void AddVisibleFullscreen(List<Rectangle> output, Rectangle bounds, List<Rectangle> above)
        {
            List<Rectangle> remaining = new List<Rectangle> { bounds };
            foreach (Rectangle cover in above)
            {
                for (int i = remaining.Count - 1; i >= 0; i--)
                {
                    Rectangle area = remaining[i];
                    Rectangle overlap = Rectangle.Intersect(area, cover);
                    if (overlap.Width <= 0 || overlap.Height <= 0)
                        continue;
                    remaining.RemoveAt(i);
                    if (area.Top < overlap.Top)
                        remaining.Add(Rectangle.FromLTRB(area.Left, area.Top, area.Right, overlap.Top));
                    if (area.Bottom > overlap.Bottom)
                        remaining.Add(Rectangle.FromLTRB(area.Left, overlap.Bottom, area.Right, area.Bottom));
                    if (area.Left < overlap.Left)
                        remaining.Add(Rectangle.FromLTRB(area.Left, overlap.Top, overlap.Left, overlap.Bottom));
                    if (area.Right > overlap.Right)
                        remaining.Add(Rectangle.FromLTRB(overlap.Right, overlap.Top, area.Right, overlap.Bottom));
                }
            }
            output.AddRange(remaining);
        }

        private static bool HasLedgeClearance(IntPtr hwnd, Rectangle bounds, Rectangle desktop, bool task)
        {
            MonitorInfo info = new MonitorInfo();
            info.Size = Marshal.SizeOf(typeof(MonitorInfo));
            IntPtr monitor = MonitorFromWindow(hwnd, 2);
            int ceiling = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info)
                ? info.Monitor.Top : desktop.Top;
            return bounds.Top >= ceiling + (task ? 0 : 9) && bounds.Top < desktop.Bottom;
        }

        private static bool CoversMonitor(IntPtr hwnd, Rectangle bounds)
        {
            if (IsZoomed(hwnd) && (GetWindowLong(hwnd, -16) & 0x00C00000) != 0)
                return false;
            IntPtr monitor = MonitorFromWindow(hwnd, 2);
            MonitorInfo info = new MonitorInfo();
            info.Size = Marshal.SizeOf(typeof(MonitorInfo));
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
                return false;

            Rectangle screen = info.Monitor.ToRectangle();
            return bounds.Left <= screen.Left + 2 && bounds.Right >= screen.Right - 2 &&
                bounds.Top <= screen.Top + 2 && bounds.Bottom >= screen.Bottom - 2;
        }

        internal sealed class LayerBuffer : IDisposable
        {
            internal Bitmap Bitmap { get; private set; }
            private IntPtr dc;
            private IntPtr dib;
            private IntPtr original;

            internal LayerBuffer(int width, int height)
            {
                IntPtr screen = GetDC(IntPtr.Zero);
                if (screen == IntPtr.Zero)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GetDC");
                try
                {
                    dc = CreateCompatibleDC(screen);
                    if (dc == IntPtr.Zero)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateCompatibleDC");

                    BitmapInfo info = new BitmapInfo();
                    info.Size = 40;
                    info.Width = width;
                    info.Height = -height; // Top-down BGRA DIB, shared with the GDI+ PArgb bitmap.
                    info.Planes = 1;
                    info.BitCount = 32;
                    IntPtr pixels;
                    dib = CreateDIBSection(screen, ref info, 0, out pixels, IntPtr.Zero, 0);
                    if (dib == IntPtr.Zero || pixels == IntPtr.Zero)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDIBSection");
                    original = SelectObject(dc, dib);
                    if (original == IntPtr.Zero || original == new IntPtr(-1))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "SelectObject");
                    Bitmap = new Bitmap(width, height, checked(width * 4), PixelFormat.Format32bppPArgb, pixels);
                }
                catch
                {
                    Dispose();
                    throw;
                }
                finally
                {
                    ReleaseDC(IntPtr.Zero, screen);
                }
            }

            internal void Present(IntPtr hwnd, Rectangle desktop)
            {
                WinPoint destination = new WinPoint(desktop.X, desktop.Y);
                WinPoint size = new WinPoint(desktop.Width, desktop.Height);
                WinPoint source = new WinPoint(0, 0);
                BlendFunction blend = new BlendFunction();
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = 1;
                if (!UpdateLayeredWindow(hwnd, IntPtr.Zero, ref destination, ref size, dc,
                    ref source, 0, ref blend, UlwAlpha))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateLayeredWindow");
            }

            public void Dispose()
            {
                if (Bitmap != null)
                {
                    Bitmap.Dispose();
                    Bitmap = null;
                }
                if (dc != IntPtr.Zero)
                {
                    if (original != IntPtr.Zero && original != new IntPtr(-1))
                        SelectObject(dc, original);
                    DeleteDC(dc);
                    dc = IntPtr.Zero;
                }
                if (dib != IntPtr.Zero)
                {
                    DeleteObject(dib);
                    dib = IntPtr.Zero;
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinPoint
        {
            internal int X;
            internal int Y;

            internal WinPoint(int x, int y) { X = x; Y = y; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinRect
        {
            internal int Left, Top, Right, Bottom;
            internal Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            internal int Size;
            internal WinRect Monitor, Work;
            internal uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiThreadInfo
        {
            internal int Size;
            internal uint Flags;
            internal IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            internal WinRect CaretRect;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfo
        {
            internal uint Size;
            internal int Width, Height;
            internal ushort Planes, BitCount;
            internal uint Compression, SizeImage;
            internal int XPelsPerMeter, YPelsPerMeter;
            internal uint ClrUsed, ClrImportant;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BlendFunction
        {
            internal byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out WinRect rect);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string text);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint key, out byte alpha, out uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out WinPoint point);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr GetCapture();
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
        [DllImport("user32.dll")] internal static extern IntPtr SetCapture(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool ReleaseCapture();
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dcDst, ref WinPoint dst,
            ref WinPoint size, IntPtr dcSrc, ref WinPoint src, uint key, ref BlendFunction blend, uint flags);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int DwmFrame(IntPtr hwnd, int attribute, out WinRect rect, int size);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int DwmInt(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("winmm.dll")] internal static extern uint timeBeginPeriod(uint milliseconds);
        [DllImport("winmm.dll")] internal static extern uint timeEndPeriod(uint milliseconds);
    }
}


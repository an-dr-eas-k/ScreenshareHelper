using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ScreenshareHelper.VirtualMonitor
{
    /// <summary>
    /// Windows treats the virtual monitor like any other monitor and moves windows onto it when a real monitor goes away
    /// (dock, lid, monitor switch). Nobody can reach them there, so this moves them back to a real monitor.
    /// </summary>
    internal static class WindowRescue
    {
        private static readonly string[] ShellClasses = { "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW" };

        // a window with less than this share of its area on real monitors counts as unreachable
        private const double MinVisibleShare = 0.1;

        /// <summary>
        /// Moves the windows lying (mostly) on a virtual monitor, or outside every real monitor (e.g. above or beside the
        /// virtual one, or left over after it was removed), to the work area of a real monitor. Returns how many were moved.
        /// </summary>
        public static int MoveOffVirtualMonitors()
        {
            var displays = ParsecVirtualDisplay.AttachedDisplays().ToList();
            var virtualDisplays = displays.Where(d => ParsecVirtualDisplay.IsVirtualMonitor(d.monitorId)).ToList();
            var virtualBounds = virtualDisplays.Select(d => d.bounds).Where(b => !b.IsEmpty).ToList();

            var virtualNames = virtualDisplays.Select(d => d.name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var targets = Screen.AllScreens.Where(s => !virtualNames.Contains(s.DeviceName)).ToList();
            if (targets.Count == 0)
                return 0;
            var realBounds = targets.Select(s => s.Bounds).ToList();
            var workArea = (targets.FirstOrDefault(s => s.Primary) ?? targets[0]).WorkingArea;

            int moved = 0;
            EnumWindows((hwnd, _) =>
            {
                try
                {
                    if (MoveIfStranded(hwnd, virtualBounds, realBounds, workArea))
                        moved++;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
                return true;
            }, IntPtr.Zero);
            return moved;
        }

        private static bool MoveIfStranded(IntPtr hwnd, List<Rectangle> virtualBounds, List<Rectangle> realBounds, Rectangle workArea)
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || GetWindowTextLength(hwnd) == 0)
                return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == Environment.ProcessId)
                return false;

            // tool and no-activate windows are overlays (e.g. the Teams sharing bar), not something to relocate
            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0)
                return false;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return false;
            var className = new StringBuilder(64);
            GetClassName(hwnd, className, className.Capacity);
            if (ShellClasses.Contains(className.ToString()))
                return false;

            if (!GetWindowRect(hwnd, out var r))
                return false;
            var rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            if (rect.Width <= 0 || rect.Height <= 0)
                return false;
            long area = (long)rect.Width * rect.Height;
            var origin = virtualBounds.FirstOrDefault(b => Overlap(rect, b) * 2 > area);
            // monitors don't overlap, so the overlaps can be summed
            long realVisible = realBounds.Sum(b => Overlap(rect, b));
            if (origin.IsEmpty && realVisible >= area * MinVisibleShare)
                return false;

            bool maximized = IsZoomed(hwnd);
            if (maximized)
            {
                ShowWindow(hwnd, SW_RESTORE);
                if (GetWindowRect(hwnd, out r))
                    rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            }

            // keep the position relative to the virtual monitor it was on; a window outside every monitor is centered
            int width = Math.Min(rect.Width, workArea.Width), height = Math.Min(rect.Height, workArea.Height);
            int x = workArea.X + (origin.IsEmpty ? (workArea.Width - width) / 2 : Math.Clamp(rect.X - origin.X, 0, workArea.Width - width));
            int y = workArea.Y + (origin.IsEmpty ? (workArea.Height - height) / 2 : Math.Clamp(rect.Y - origin.Y, 0, workArea.Height - height));
            // asynchronous: a hung window must not block us; a maximized one has to be in place before it is maximized again
            uint flags = SWP_NOZORDER | SWP_NOACTIVATE | (maximized ? 0 : SWP_ASYNCWINDOWPOS);
            bool ok = SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, flags);
            if (maximized)
                ShowWindow(hwnd, SW_MAXIMIZE);
            return ok;
        }

        private static long Overlap(Rectangle a, Rectangle b)
        {
            var i = Rectangle.Intersect(a, b);
            return i.IsEmpty ? 0 : (long)i.Width * i.Height;
        }

        #region Win32
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x80;
        private const long WS_EX_NOACTIVATE = 0x08000000;
        private const int DWMWA_CLOAKED = 14;
        private const int SW_MAXIMIZE = 3;
        private const int SW_RESTORE = 9;
        private const uint SWP_NOZORDER = 0x4;
        private const uint SWP_NOACTIVATE = 0x10;
        private const uint SWP_ASYNCWINDOWPOS = 0x4000;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        #endregion
    }
}

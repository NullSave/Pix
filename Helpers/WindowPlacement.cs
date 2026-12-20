using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NullSave.Pix
{

    /// <summary>
    /// Reads and sets window positions in physical screen pixels.
    /// <para>
    /// WPF's Left, Top, Width and Height are device-independent units scaled by the monitor a window is on, so the same
    /// numbers mean different places on a 100% monitor and a 150% one. A position read from a window on one monitor and
    /// given to a new window lands somewhere else, often on the main monitor. Working through the window handle in real
    /// pixels puts a window exactly over another one, or back where it was last time, whatever each monitor's scaling.
    /// </para>
    /// </summary>
    internal static class WindowPlacement
    {

        #region Constants

        private const int WPF_RESTORETOMAXIMIZED = 0x2;

        #endregion

        #region Public Methods

        /// <summary>
        /// The window's restored bounds in screen pixels and whether it is maximized (or minimized from maximized), or
        /// null if it has no handle.
        /// </summary>
        public static WindowBounds? Get(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            var placement = new NativeMethods.WINDOWPLACEMENT { length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>() };
            if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowPlacement(hwnd, ref placement))
            {
                return null;
            }

            // The restored bounds are in workspace coordinates, measured from the work area (the part of the monitor the
            // taskbar leaves free) rather than from the monitor's corner.
            var rect = placement.rcNormalPosition;
            if (GetMonitorInfo(NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTONEAREST)) is { } monitor)
            {
                int dx = monitor.rcWork.left - monitor.rcMonitor.left;
                int dy = monitor.rcWork.top - monitor.rcMonitor.top;
                rect.left += dx;
                rect.right += dx;
                rect.top += dy;
                rect.bottom += dy;
            }

            bool maximized = window.WindowState == WindowState.Maximized
                || (window.WindowState == WindowState.Minimized && (placement.flags & WPF_RESTORETOMAXIMIZED) != 0);

            return new WindowBounds(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top, maximized);
        }

        /// <summary>
        /// Moves a window that has a handle but isn't showing yet to <paramref name="bounds"/>, ignoring
        /// <see cref="WindowBounds.Maximized"/>: maximize it afterwards so it fills the monitor it is now on. Bounds that
        /// are no longer on any monitor (one was unplugged) are moved onto the nearest one.
        /// </summary>
        public static void Apply(Window window, WindowBounds bounds)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            var rect = new NativeMethods.RECT
            {
                left = bounds.Left,
                top = bounds.Top,
                right = bounds.Left + bounds.Width,
                bottom = bounds.Top + bounds.Height
            };

            // Keep the title bar reachable: if the top middle of the window isn't on any monitor, centre the window on the
            // nearest monitor instead.
            var grip = new NativeMethods.POINT { x = rect.left + bounds.Width / 2, y = rect.top + 8 };
            if (NativeMethods.MonitorFromPoint(grip, NativeMethods.MONITOR_DEFAULTTONULL) == IntPtr.Zero
                && GetMonitorInfo(NativeMethods.MonitorFromRect(ref rect, NativeMethods.MONITOR_DEFAULTTONEAREST)) is { } monitor)
            {
                var work = monitor.rcWork;
                int width = Math.Min(bounds.Width, work.right - work.left);
                int height = Math.Min(bounds.Height, work.bottom - work.top);
                rect.left = work.left + (work.right - work.left - width) / 2;
                rect.top = work.top + (work.bottom - work.top - height) / 2;
                rect.right = rect.left + width;
                rect.bottom = rect.top + height;
            }

            // Arriving on a monitor with different scaling makes Windows rescale the window, which changes its size. The
            // second move sets the size exactly, now that the window is on the right monitor.
            for (int i = 0; i < 2; i++)
            {
                NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top,
                    NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            }
        }

        #endregion

        #region Private Methods

        private static NativeMethods.MONITORINFO? GetMonitorInfo(IntPtr monitor)
        {
            var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            return monitor != IntPtr.Zero && NativeMethods.GetMonitorInfo(monitor, ref info) ? info : null;
        }

        #endregion

    }

}

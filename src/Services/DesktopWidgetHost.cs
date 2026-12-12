using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SimpleAutoBackup.Services;

internal static class DesktopWidgetHost
{
    private const int GwlExStyle = -20;
    private const int GwlpHwndParent = -8;
    private const uint EventSystemDesktopSwitch = 0x0020;
    private const uint WineventSkipOwnProcess = 0x0002;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExAppWindow = 0x00040000L;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNotTopmost = new(-2);

    public static void AttachToDesktop(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("The widget window has not been created.");
        }

        var desktop = FindWindow("Progman", null);
        if (desktop == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The Windows desktop window was not found.");
        }

        var extendedStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        extendedStyle = (extendedStyle | WsExToolWindow) & ~WsExAppWindow;
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(extendedStyle));
        // Keep the widget in the shell desktop's z-order instead of making it topmost.
        SetWindowLongPtr(handle, GwlpHwndParent, desktop);

        if (!SetWindowPos(
                handle,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged | SwpNoOwnerZOrder))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The widget could not be attached to the Windows desktop.");
        }
    }

    public static void SetClickThrough(Window window, bool enabled)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("The widget window has not been created.");
        }

        var extendedStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        var updatedStyle = enabled
            ? extendedStyle | WsExTransparent
            : extendedStyle & ~WsExTransparent;
        if (updatedStyle == extendedStyle)
        {
            return;
        }

        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(updatedStyle));
        if (!SetWindowPos(
                handle,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The widget click-through setting could not be applied.");
        }
    }

    public static void SetTopmost(Window window, bool enabled)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var insertAfter = enabled ? HwndTopmost : HwndNotTopmost;
        if (!SetWindowPos(
                handle,
                insertAfter,
                0,
                0,
                0,
                0,
                SwpNoSize | SwpNoMove | SwpNoActivate))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "The widget always-on-top setting could not be applied.");
        }
    }

    public static IDisposable WatchVirtualDesktopSwitch(Action callback)
    {
        WinEventDelegate eventCallback = (_, eventType, _, _, _, _, _) =>
        {
            if (eventType == EventSystemDesktopSwitch)
            {
                callback();
            }
        };
        var hook = SetWinEventHook(
            EventSystemDesktopSwitch,
            EventSystemDesktopSwitch,
            IntPtr.Zero,
            eventCallback,
            0,
            0,
            WineventSkipOwnProcess);
        if (hook == IntPtr.Zero)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "The widget could not monitor virtual desktop changes.");
        }

        return new WinEventSubscription(hook, eventCallback);
    }

    public static void MoveToCurrentVirtualDesktop(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("The widget window has not been created.");
        }

        var manager = (IVirtualDesktopManager)new VirtualDesktopManagerCom();
        try
        {
            manager.IsWindowOnCurrentVirtualDesktop(handle, out var isOnCurrentDesktop);
            if (isOnCurrentDesktop)
            {
                return;
            }

            var desktopId = GetCurrentVirtualDesktopId(manager, handle);
            manager.MoveWindowToDesktop(handle, ref desktopId);
        }
        finally
        {
            Marshal.ReleaseComObject(manager);
        }
    }

    private static Guid GetCurrentVirtualDesktopId(
        IVirtualDesktopManager manager,
        IntPtr excludedWindow)
    {
        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow != IntPtr.Zero
            && foregroundWindow != excludedWindow
            && TryGetCurrentDesktopId(manager, foregroundWindow, out var foregroundDesktopId))
        {
            return foregroundDesktopId;
        }

        var visibleWindows = new List<IntPtr>();
        EnumWindows(
            (window, _) =>
            {
                if (window != excludedWindow && IsWindowVisible(window))
                {
                    visibleWindows.Add(window);
                }

                return true;
            },
            IntPtr.Zero);
        foreach (var window in visibleWindows)
        {
            if (TryGetCurrentDesktopId(manager, window, out var desktopId))
            {
                return desktopId;
            }
        }

        throw new InvalidOperationException("The active virtual desktop could not be determined.");
    }

    private static bool TryGetCurrentDesktopId(
        IVirtualDesktopManager manager,
        IntPtr window,
        out Guid desktopId)
    {
        desktopId = Guid.Empty;
        try
        {
            manager.IsWindowOnCurrentVirtualDesktop(window, out var isOnCurrentDesktop);
            if (!isOnCurrentDesktop)
            {
                return false;
            }

            manager.GetWindowDesktopId(window, out desktopId);
            return true;
        }
        catch (COMException)
        {
            return false;
        }
    }

    private sealed class WinEventSubscription(
        IntPtr hook,
        WinEventDelegate callback) : IDisposable
    {
        private readonly IntPtr _hook = hook;
        private readonly WinEventDelegate _callback = callback;

        public void Dispose()
        {
            GC.KeepAlive(_callback);
            if (!UnhookWinEvent(_hook))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "The widget virtual desktop listener could not be removed.");
            }
        }
    }

    private static IntPtr GetWindowLongPtr(IntPtr window, int index) =>
        IntPtr.Size == 8
            ? GetWindowLongPtr64(window, index)
            : new IntPtr(GetWindowLong32(window, index));

    private static IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value)
    {
        Marshal.SetLastPInvokeError(0);
        var previousValue = IntPtr.Size == 8
            ? SetWindowLongPtr64(window, index, value)
            : new IntPtr(SetWindowLong32(window, index, value.ToInt32()));
        var error = Marshal.GetLastPInvokeError();
        if (previousValue == IntPtr.Zero && error != 0)
        {
            throw new Win32Exception(error);
        }

        return previousValue;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr window, int index, int value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr window,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    private delegate void WinEventDelegate(
        IntPtr hook,
        uint eventType,
        IntPtr window,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime);

    [ComImport]
    [Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        void IsWindowOnCurrentVirtualDesktop(
            IntPtr topLevelWindow,
            [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);

        void GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);

        void MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }

    [ComImport]
    [Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
    [ClassInterface(ClassInterfaceType.None)]
    private class VirtualDesktopManagerCom
    {
    }

    private delegate bool EnumWindowsDelegate(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsDelegate callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr module,
        WinEventDelegate callback,
        uint processId,
        uint threadId,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);
}

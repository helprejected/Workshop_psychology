// Pins a single window to all virtual desktops ("Show this window on all desktops").
//
// Uses the shell's undocumented virtual-desktop COM services:
//   IServiceProvider (ImmersiveShell) -> IVirtualDesktopPinnedApps (PinView)
//                                     -> IApplicationViewCollection (GetViewForHwnd)
//
// Interface GUIDs and vtable order must match the shell exactly; a wrong slot calls
// the wrong function pointer. References cross-checked against:
//   - Ciantic/VirtualDesktopAccessor (dllmain.h, Win10Desktops.h)
//   - MScholtes/VirtualDesktop (VirtualDesktop11-24H2.cs, v1.21)
//   - microsoft/TypeAgent (WindowsVirtualDesktopService.cs)
//   - WillyGarage/roost (Roost.Interop/ComInternal.cs)
//
// Only the slots we call are declared, in their native order. BOOLs are int (4 bytes),
// and every method is [PreserveSig] so HRESULTs are inspected instead of thrown.
//
// Scope: window-only pin (PinView), never app-wide pinning (PinAppID) and never any
// desktop switching/moving. TryPin acquires the shell services per call so it does not
// keep COM state alive across threads or desktop/shell restarts.

using System;
using System.Runtime.InteropServices;

public static class DesktopPin
{
    // ImmersiveShell coclass (also serves as the service id for IVirtualDesktopPinnedApps).
    private static readonly Guid ClsidImmersiveShell =
        new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239");

    // Service id used with IServiceProvider::QueryService for IVirtualDesktopPinnedApps.
    private static readonly Guid ClsidVirtualDesktopPinnedApps =
        new Guid("B5A399E7-1C87-46B8-88E9-FC5747B171BD");

    // IID_IVirtualDesktopPinnedApps
    private static readonly Guid IidVirtualDesktopPinnedApps =
        new Guid("4CE81583-1E4C-4632-A621-07A53543148F");

    // IID_IApplicationViewCollection (used as both service id and riid).
    private static readonly Guid IidApplicationViewCollection =
        new Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5");

    // IServiceProvider (the "10" variant exposed by ImmersiveShell).
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    private interface IServiceProvider10
    {
        [PreserveSig]
        int QueryService(
            ref Guid service,
            ref Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
    }

    // IApplicationViewCollection: only the leading slots up to GetViewForHwnd are needed.
    // Slot order: 3 GetViews, 4 GetViewsByZOrder, 5 GetViewsByAppUserModelId, 6 GetViewForHwnd.
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5")]
    private interface IApplicationViewCollection
    {
        [PreserveSig] int GetViews(out IntPtr array);
        [PreserveSig] int GetViewsByZOrder(out IntPtr array);
        [PreserveSig] int GetViewsByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr array);
        [PreserveSig] int GetViewForHwnd(IntPtr hwnd, out IntPtr view);
    }

    // IVirtualDesktopPinnedApps: all six slots, in native order.
    // Slot order: 3 IsAppIdPinned, 4 PinAppID, 5 UnpinAppID, 6 IsViewPinned, 7 PinView, 8 UnpinView.
    // The view is passed as a raw IApplicationView* (obtained from GetViewForHwnd) so no
    // QueryInterface or IInspectable marshaling is involved on the view object.
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("4CE81583-1E4C-4632-A621-07A53543148F")]
    private interface IVirtualDesktopPinnedApps
    {
        [PreserveSig] int IsAppIdPinned([MarshalAs(UnmanagedType.LPWStr)] string appId, out int pinned);
        [PreserveSig] int PinAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        [PreserveSig] int UnpinAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        [PreserveSig] int IsViewPinned(IntPtr view, out int pinned);
        [PreserveSig] int PinView(IntPtr view);
        [PreserveSig] int UnpinView(IntPtr view);
    }

    /// <summary>
    /// Pins the window identified by <paramref name="hwnd"/> to all virtual desktops.
    /// Returns true when the window is pinned after the call (including when it was already
    /// pinned, or when another window of the same app already is). Returns false on any
    /// failure without throwing. Never pins the whole application and never switches desktops.
    /// </summary>
    public static bool TryPin(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return false;

        object shellObject = null;
        object pinnedRaw = null;
        object viewsRaw = null;
        IntPtr view = IntPtr.Zero;

        try
        {
            Type shellType = Type.GetTypeFromCLSID(ClsidImmersiveShell);
            if (shellType == null)
                return false;

            shellObject = Activator.CreateInstance(shellType);
            IServiceProvider10 shell = shellObject as IServiceProvider10;
            if (shell == null)
                return false;

            Guid pinnedService = ClsidVirtualDesktopPinnedApps;
            Guid pinnedIid = IidVirtualDesktopPinnedApps;
            int hr = shell.QueryService(ref pinnedService, ref pinnedIid, out pinnedRaw);
            if (hr < 0 || pinnedRaw == null)
                return false;

            IVirtualDesktopPinnedApps pinnedApps = pinnedRaw as IVirtualDesktopPinnedApps;
            if (pinnedApps == null)
                return false;

            Guid viewsIid = IidApplicationViewCollection;
            hr = shell.QueryService(ref viewsIid, ref viewsIid, out viewsRaw);
            if (hr < 0 || viewsRaw == null)
                return false;

            IApplicationViewCollection viewCollection = viewsRaw as IApplicationViewCollection;
            if (viewCollection == null)
                return false;

            // HWND -> shell view object. The returned pointer is add-ref'd and owned by us.
            hr = viewCollection.GetViewForHwnd(hwnd, out view);
            if (hr < 0 || view == IntPtr.Zero)
            {
                view = IntPtr.Zero;
                return false;
            }

            int isPinned;
            hr = pinnedApps.IsViewPinned(view, out isPinned);
            if (hr < 0)
                return false;
            if (isPinned != 0)
                return true; // already pinned: idempotent, no second PinView call

            hr = pinnedApps.PinView(view);
            if (hr < 0)
                return false;

            // Trust only the shell's state, not the call's HRESULT alone.
            isPinned = 0;
            hr = pinnedApps.IsViewPinned(view, out isPinned);
            if (hr < 0)
                return false;
            return isPinned != 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (view != IntPtr.Zero)
            {
                try { Marshal.Release(view); }
                catch { }
            }
            ReleaseComObject(viewsRaw);
            ReleaseComObject(pinnedRaw);
            ReleaseComObject(shellObject);
        }
    }

    private static void ReleaseComObject(object value)
    {
        if (value == null)
            return;
        try
        {
            if (Marshal.IsComObject(value))
                Marshal.ReleaseComObject(value);
        }
        catch
        {
        }
    }
}

// Lists active Windows audio capture endpoints (Core Audio) and remembers the
// user's chosen input device per user under LocalApplicationData\MurmurBuddy.
//
// Scope: enumeration and a local preference only. No audio is captured, no
// endpoint state is changed and the system default device is never touched.
// Errors are surfaced to the caller as exceptions (COM/HRESULT, file I/O).

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class AudioInputs
{
    private const string SettingsFolderName = "MurmurBuddy";
    private const string SettingsFileName = "audio-input.txt";

    private static readonly object SettingsLock = new object();
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    // Test seam: when set, settings live in this directory instead of
    // LocalApplicationData\MurmurBuddy. Left null in normal use.
    internal static string SettingsDirectoryOverride { get; set; }

    // ---- Core Audio interop -------------------------------------------------

    private const int DEVICE_STATE_ACTIVE = 0x00000001;
    private const int STGM_READ = 0;
    private const int COINIT_APARTMENTTHREADED = 0x2;
    private const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
    private const ushort VT_LPWSTR = 31;

    // PKEY_Device_FriendlyName
    private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new PROPERTYKEY
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14
    };

    private enum EDataFlow
    {
        eRender = 0,
        eCapture = 1,
        eAll = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    // PROPVARIANT is 24 bytes on x64 and 16 bytes on x86; the two pointer-sized
    // fields give the same layout on both (the second is padding/union space).
    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr pointerValue;
        public IntPtr pointerValue2;
    }

    // MMDeviceEnumerator coclass.
    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    // Only the leading slots up to the one we call are declared, in native order.
    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, int role, out IMMDevice ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
        [PreserveSig] int GetId(out IntPtr ppstrId);
        [PreserveSig] int GetState(out int pdwState);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PropVariant pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PropVariant pv);
        [PreserveSig] int Commit();
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, int dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    // ---- Device enumeration -------------------------------------------------

    /// <summary>
    /// Returns the active audio capture endpoints (including USB microphones) as
    /// endpoint ID -> friendly name. Throws on COM/HRESULT failures.
    /// </summary>
    public static Dictionary<string, string> ListActive()
    {
        Dictionary<string, string> result =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        int initHr = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
        if (initHr < 0 && initHr != RPC_E_CHANGED_MODE)
            Marshal.ThrowExceptionForHR(initHr);
        bool mustUninitialize = initHr >= 0;

        IMMDeviceEnumerator enumerator = null;
        IMMDeviceCollection collection = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();

            int hr = enumerator.EnumAudioEndpoints(EDataFlow.eCapture, DEVICE_STATE_ACTIVE, out collection);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            if (collection == null) return result;

            uint count;
            hr = collection.GetCount(out count);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);

            for (uint i = 0; i < count; i++)
            {
                IMMDevice device = null;
                IPropertyStore store = null;
                try
                {
                    hr = collection.Item(i, out device);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    if (device == null) continue;

                    IntPtr idPtr;
                    hr = device.GetId(out idPtr);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);

                    string id;
                    try
                    {
                        id = idPtr == IntPtr.Zero ? null : Marshal.PtrToStringUni(idPtr);
                    }
                    finally
                    {
                        if (idPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(idPtr);
                    }
                    if (string.IsNullOrEmpty(id)) continue;

                    hr = device.OpenPropertyStore(STGM_READ, out store);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);

                    string name = null;
                    if (store != null)
                    {
                        PROPERTYKEY friendlyNameKey = PKEY_Device_FriendlyName;
                        PropVariant value;
                        hr = store.GetValue(ref friendlyNameKey, out value);
                        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                        try
                        {
                            if (value.vt == VT_LPWSTR && value.pointerValue != IntPtr.Zero)
                                name = Marshal.PtrToStringUni(value.pointerValue);
                        }
                        finally
                        {
                            PropVariantClear(ref value);
                        }
                    }

                    result[id] = name ?? string.Empty;
                }
                finally
                {
                    ReleaseComObject(store);
                    ReleaseComObject(device);
                }
            }
        }
        finally
        {
            ReleaseComObject(collection);
            ReleaseComObject(enumerator);
            if (mustUninitialize) CoUninitialize();
        }

        return result;
    }

    private static void ReleaseComObject(object value)
    {
        if (value == null) return;
        try
        {
            if (Marshal.IsComObject(value))
                Marshal.ReleaseComObject(value);
        }
        catch
        {
        }
    }

    // ---- Saved selection ----------------------------------------------------

    // Settings file format: line 1 is the endpoint ID, the remainder is the
    // display name captured when it was saved.

    private static string SettingsDirectory
    {
        get
        {
            string over = SettingsDirectoryOverride;
            if (!string.IsNullOrEmpty(over)) return over;

            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root))
                throw new InvalidOperationException("The LocalApplicationData folder is not available.");
            return Path.Combine(root, SettingsFolderName);
        }
    }

    private static string SettingsPath
    {
        get { return Path.Combine(SettingsDirectory, SettingsFileName); }
    }

    /// <summary>
    /// Returns the saved endpoint ID, or null when no input has been saved.
    /// Throws on file I/O failures.
    /// </summary>
    public static string Load()
    {
        lock (SettingsLock)
        {
            string id, name;
            return TryReadSaved(out id, out name) ? id : null;
        }
    }

    /// <summary>
    /// Returns the display name saved alongside the endpoint ID, or null when
    /// no input (or no name) has been saved. Throws on file I/O failures.
    /// </summary>
    public static string SavedName()
    {
        lock (SettingsLock)
        {
            string id, name;
            if (!TryReadSaved(out id, out name)) return null;
            return name;
        }
    }

    /// <summary>
    /// Saves the endpoint ID and display name for the current user. A null
    /// (or blank) ID clears the saved selection. Throws on file I/O failures.
    /// </summary>
    public static void Save(string id, string name)
    {
        lock (SettingsLock)
        {
            string path = SettingsPath;

            if (string.IsNullOrWhiteSpace(id))
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path));

            string temp = path + ".tmp";
            File.WriteAllText(temp, id + "\n" + (name ?? string.Empty), Utf8NoBom);
            if (File.Exists(path))
                File.Replace(temp, path, null);
            else
                File.Move(temp, path);
        }
    }

    private static bool TryReadSaved(out string id, out string name)
    {
        id = null;
        name = null;

        string path = SettingsPath;
        string text;
        try
        {
            if (!File.Exists(path)) return false;
            text = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }

        int newline = text.IndexOf('\n');
        string idPart = newline >= 0 ? text.Substring(0, newline) : text;
        if (idPart.EndsWith("\r", StringComparison.Ordinal))
            idPart = idPart.Substring(0, idPart.Length - 1);
        if (idPart.Trim().Length == 0) return false;

        id = idPart;
        if (newline >= 0)
        {
            string namePart = text.Substring(newline + 1);
            if (namePart.Length > 0) name = namePart;
        }
        return true;
    }
}

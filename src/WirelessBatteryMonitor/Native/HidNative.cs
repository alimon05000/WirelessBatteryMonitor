using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WirelessBatteryMonitor.Native;

/// <summary>
/// Safe Win32 HID &amp; SetupAPI interop with overlapped timed I/O so polling never blocks or deadlocks.
/// </summary>
internal static class HidNative
{
    public const uint DIGCF_PRESENT = 0x00000002;
    public const uint DIGCF_DEVICEINTERFACE = 0x00000010;

    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 0x00000001;
    public const uint FILE_SHARE_WRITE = 0x00000002;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_OVERLAPPED = 0x40000000;

    public const int ERROR_IO_PENDING = 997;
    public const uint WAIT_OBJECT_0 = 0x00000000;

    public const uint HIDP_STATUS_SUCCESS = 0x00110000;

    public enum HIDP_REPORT_TYPE : int
    {
        HidP_Input = 0,
        HidP_Output = 1,
        HidP_Feature = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct HIDP_VALUE_CAPS
    {
        [FieldOffset(0)] public ushort UsagePage;
        [FieldOffset(2)] public byte ReportID;
        [FieldOffset(3)] [MarshalAs(UnmanagedType.U1)] public bool IsAlias;
        [FieldOffset(4)] public ushort BitField;
        [FieldOffset(6)] public ushort LinkCollection;
        [FieldOffset(8)] public ushort LinkUsage;
        [FieldOffset(10)] public ushort LinkUsagePage;
        [FieldOffset(12)] [MarshalAs(UnmanagedType.U1)] public bool IsRange;
        [FieldOffset(13)] [MarshalAs(UnmanagedType.U1)] public bool IsStringRange;
        [FieldOffset(14)] [MarshalAs(UnmanagedType.U1)] public bool IsDesignatorRange;
        [FieldOffset(15)] [MarshalAs(UnmanagedType.U1)] public bool IsAbsolute;
        [FieldOffset(16)] [MarshalAs(UnmanagedType.U1)] public bool HasNull;
        [FieldOffset(17)] public byte Reserved;
        [FieldOffset(18)] public ushort BitSize;
        [FieldOffset(20)] public ushort ReportCount;
        [FieldOffset(32)] public uint UnitsExp;
        [FieldOffset(36)] public uint Units;
        [FieldOffset(40)] public int LogicalMin;
        [FieldOffset(44)] public int LogicalMax;
        [FieldOffset(48)] public int PhysicalMin;
        [FieldOffset(52)] public int PhysicalMax;
        // Range union (Offset 56..71)
        [FieldOffset(56)] public ushort UsageMin;
        [FieldOffset(58)] public ushort UsageMax;
        // NotRange union (Offset 56..71)
        [FieldOffset(56)] public ushort Usage;
        [FieldOffset(70)] public ushort DataIndexMax;
    }

    public sealed record HidDeviceInfo(
        string DevicePath,
        ushort VendorId,
        ushort ProductId,
        ushort VersionNumber,
        ushort UsagePage,
        ushort Usage,
        ushort InputReportLength,
        ushort OutputReportLength,
        ushort FeatureReportLength,
        string? ProductName,
        string? ManufacturerName,
        string? SerialNumber,
        string? InstanceId,
        Guid? ContainerId);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SetupDiGetClassDevs(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, byte[] buffer, uint bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_GetManufacturerString(SafeFileHandle hidDeviceObject, byte[] buffer, uint bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_GetSerialNumberString(SafeFileHandle hidDeviceObject, byte[] buffer, uint bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern uint HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern uint HidP_GetValueCaps(
        HIDP_REPORT_TYPE reportType,
        [Out] HIDP_VALUE_CAPS[] valueCaps,
        ref ushort valueCapsLength,
        IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    public static extern uint HidP_GetUsageValue(
        HIDP_REPORT_TYPE reportType,
        ushort usagePage,
        ushort linkCollection,
        ushort usage,
        out uint usageValue,
        IntPtr preparsedData,
        byte[] report,
        uint reportLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, uint reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, uint reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_SetOutputReport(SafeFileHandle hidDeviceObject, byte[] reportBuffer, uint reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_GetInputReport(SafeFileHandle hidDeviceObject, byte[] reportBuffer, uint reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_FlushQueue(SafeFileHandle hidDeviceObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool ReadFile(
        SafeFileHandle hFile,
        byte* lpBuffer,
        uint nNumberOfBytesToRead,
        IntPtr lpNumberOfBytesRead,
        NativeOverlapped* lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool WriteFile(
        SafeFileHandle hFile,
        byte* lpBuffer,
        uint nNumberOfBytesToWrite,
        IntPtr lpNumberOfBytesWritten,
        NativeOverlapped* lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool GetOverlappedResult(
        SafeFileHandle hFile,
        NativeOverlapped* lpOverlapped,
        out uint lpNumberOfBytesTransferred,
        [MarshalAs(UnmanagedType.Bool)] bool bWait);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool CancelIoEx(SafeFileHandle hFile, NativeOverlapped* lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateEvent(IntPtr lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    public static List<string> EnumerateHidDevicePaths()
    {
        var paths = new List<string>();
        HidD_GetHidGuid(out Guid hidGuid);

        IntPtr infoSet = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (infoSet == IntPtr.Zero || infoSet == new IntPtr(-1))
            return paths;

        try
        {
            uint index = 0;
            var ifaceData = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };

            while (SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref hidGuid, index++, ref ifaceData))
            {
                SetupDiGetDeviceInterfaceDetail(infoSet, ref ifaceData, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                if (reqSize == 0)
                    continue;

                IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                try
                {
                    int structSize = IntPtr.Size == 8 ? 8 : 6;
                    Marshal.WriteInt32(detailBuf, structSize);

                    if (SetupDiGetDeviceInterfaceDetail(infoSet, ref ifaceData, detailBuf, reqSize, out _, IntPtr.Zero))
                    {
                        IntPtr pathPtr = IntPtr.Add(detailBuf, 4);
                        var path = Marshal.PtrToStringUni(pathPtr);
                        if (!string.IsNullOrWhiteSpace(path))
                            paths.Add(path);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(infoSet);
        }

        return paths;
    }

    private static readonly object _hidCacheLock = new();
    private static List<HidDeviceInfo>? _cachedHidDevices;
    private static long _hidCacheTicksMs;

    /// <summary>
    /// Invalidates the shared HID device enumeration cache (called on WM_DEVICECHANGE, sleep resume, or manual refresh).
    /// </summary>
    public static void InvalidateDeviceCache()
    {
        lock (_hidCacheLock)
        {
            _cachedHidDevices = null;
            _hidCacheTicksMs = 0;
        }
    }

    /// <summary>
    /// Returns a shared cached snapshot of HID devices to avoid repeatedly sending synchronous USB
    /// GET_DESCRIPTOR string control transfers to high-polling gaming mice/keyboards on every background poll!
    /// </summary>
    public static List<HidDeviceInfo> GetCachedHidDevices(int maxAgeSeconds = 120)
    {
        long now = Environment.TickCount64;
        lock (_hidCacheLock)
        {
            if (_cachedHidDevices is not null && (now - _hidCacheTicksMs) < maxAgeSeconds * 1000L)
            {
                return _cachedHidDevices;
            }
        }

        var fresh = EnumerateHidDevices();
        lock (_hidCacheLock)
        {
            _cachedHidDevices = fresh;
            _hidCacheTicksMs = Environment.TickCount64;
            return fresh;
        }
    }

    public static List<HidDeviceInfo> EnumerateHidDevices()
    {
        var list = new List<HidDeviceInfo>();
        foreach (var path in EnumerateHidDevicePaths())
        {
            var info = TryQueryHidDeviceInfo(path);
            if (info is not null)
                list.Add(info);
        }
        return list;
    }

    public static HidDeviceInfo? TryQueryHidDeviceInfo(string path)
    {
        // Open with access = 0 (metadata query only) so even mice/keyboards locked by Windows raw input can be inspected!
        using var handle = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            return null;

        var attrs = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
        if (!HidD_GetAttributes(handle, ref attrs))
            return null;

        ushort usagePage = 0, usage = 0, inLen = 0, outLen = 0, featLen = 0;
        if (HidD_GetPreparsedData(handle, out IntPtr preparsed) && preparsed != IntPtr.Zero)
        {
            try
            {
                if (HidP_GetCaps(preparsed, out HIDP_CAPS caps) == HIDP_STATUS_SUCCESS)
                {
                    usagePage = caps.UsagePage;
                    usage = caps.Usage;
                    inLen = caps.InputReportByteLength;
                    outLen = caps.OutputReportByteLength;
                    featLen = caps.FeatureReportByteLength;
                }
            }
            finally
            {
                HidD_FreePreparsedData(preparsed);
            }
        }

        var prod = ReadHidString(handle, HidD_GetProductString);
        var mfg = ReadHidString(handle, HidD_GetManufacturerString);
        var serial = ReadHidString(handle, HidD_GetSerialNumberString);
        var (instanceId, containerId) = CfgMgr32Native.GetDeviceInterfaceMetadata(path);

        return new HidDeviceInfo(
            path,
            attrs.VendorID,
            attrs.ProductID,
            attrs.VersionNumber,
            usagePage,
            usage,
            inLen,
            outLen,
            featLen,
            prod,
            mfg,
            serial,
            instanceId,
            containerId);
    }

    private delegate bool HidStringGetter(SafeFileHandle handle, byte[] buf, uint len);

    private static string? ReadHidString(SafeFileHandle handle, HidStringGetter getter)
    {
        var buf = new byte[256];
        if (!getter(handle, buf, (uint)buf.Length))
            return null;
        var text = Encoding.Unicode.GetString(buf);
        int nul = text.IndexOf('\0');
        if (nul >= 0) text = text[..nul];
        text = text.Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public static SafeFileHandle OpenHidOverlapped(string path, bool writeAccess)
    {
        uint access = writeAccess ? (GENERIC_READ | GENERIC_WRITE) : GENERIC_READ;
        return CreateFile(path, access, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
    }

    public static unsafe int ReadWithTimeout(SafeFileHandle handle, byte[] buffer, int timeoutMs)
    {
        IntPtr evt = CreateEvent(IntPtr.Zero, bManualReset: true, bInitialState: false, null);
        if (evt == IntPtr.Zero)
            return -1;

        try
        {
            var overlapped = new NativeOverlapped { EventHandle = evt };
            fixed (byte* ptr = buffer)
            {
                bool ok = ReadFile(handle, ptr, (uint)buffer.Length, IntPtr.Zero, &overlapped);
                if (ok)
                {
                    return GetOverlappedResult(handle, &overlapped, out uint bytesRead, bWait: false) ? (int)bytesRead : -1;
                }

                int err = Marshal.GetLastWin32Error();
                if (err != ERROR_IO_PENDING)
                    return -1;

                uint wait = WaitForSingleObject(evt, (uint)timeoutMs);
                if (wait == WAIT_OBJECT_0)
                {
                    return GetOverlappedResult(handle, &overlapped, out uint bytesRead, bWait: false) ? (int)bytesRead : -1;
                }

                // Timeout — cancel pending I/O safely before returning so stack memory (overlapped/buffer) is never written after return!
                CancelIoEx(handle, &overlapped);
                GetOverlappedResult(handle, &overlapped, out _, bWait: true);
                return 0;
            }
        }
        finally
        {
            CloseHandle(evt);
        }
    }

    public static unsafe bool WriteWithTimeout(SafeFileHandle handle, byte[] buffer, int timeoutMs)
    {
        IntPtr evt = CreateEvent(IntPtr.Zero, bManualReset: true, bInitialState: false, null);
        if (evt == IntPtr.Zero)
            return false;

        try
        {
            var overlapped = new NativeOverlapped { EventHandle = evt };
            fixed (byte* ptr = buffer)
            {
                bool ok = WriteFile(handle, ptr, (uint)buffer.Length, IntPtr.Zero, &overlapped);
                if (ok)
                {
                    return GetOverlappedResult(handle, &overlapped, out uint written, bWait: false) && written > 0;
                }

                int err = Marshal.GetLastWin32Error();
                if (err != ERROR_IO_PENDING)
                    return false;

                uint wait = WaitForSingleObject(evt, (uint)timeoutMs);
                if (wait == WAIT_OBJECT_0)
                {
                    return GetOverlappedResult(handle, &overlapped, out uint written, bWait: false) && written > 0;
                }

                CancelIoEx(handle, &overlapped);
                GetOverlappedResult(handle, &overlapped, out _, bWait: true);
                return false;
            }
        }
        finally
        {
            CloseHandle(evt);
        }
    }
}

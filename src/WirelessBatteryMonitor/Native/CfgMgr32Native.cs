using System.Runtime.InteropServices;
using System.Text;

namespace WirelessBatteryMonitor.Native;

/// <summary>
/// Safe P/Invoke wrappers around Windows Configuration Manager (cfgmgr32.dll)
/// to query PnP device nodes, DEVPKEY_Device_BatteryLevel, ContainerId, Bluetooth MAC/CoD, and connection state.
/// </summary>
internal static class CfgMgr32Native
{
    public const uint CR_SUCCESS = 0;
    public const uint CR_BUFFER_SMALL = 0x1A;

    public const uint CM_GETIDLIST_FILTER_NONE = 0x00000000;
    public const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;

    public const uint CM_LOCATE_DEVNODE_NORMAL = 0x00000000;
    public const uint CM_LOCATE_DEVNODE_PHANTOM = 0x00000001;

    public const uint DN_STARTED = 0x00000008;

    public const uint DEVPROP_TYPE_BYTE = 0x00000003;
    public const uint DEVPROP_TYPE_UINT32 = 0x00000007;
    public const uint DEVPROP_TYPE_GUID = 0x0000000D;
    public const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
    public const uint DEVPROP_TYPE_STRING = 0x00000012;
    public const uint DEVPROP_TYPE_STRING_LIST = 0x00002012;

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;

        public DEVPROPKEY(string guid, uint pid)
        {
            fmtid = new Guid(guid);
            this.pid = pid;
        }
    }

    // Standard Windows PnP & Bluetooth DEVPKEYs
    public static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc = new("A45C254E-DF1C-4EFD-8020-67D146A850E0", 2);
    public static readonly DEVPROPKEY DEVPKEY_Device_HardwareIds = new("A45C254E-DF1C-4EFD-8020-67D146A850E0", 3);
    public static readonly DEVPROPKEY DEVPKEY_Device_ClassGuid = new("A45C254E-DF1C-4EFD-8020-67D146A850E0", 10);
    public static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new("A45C254E-DF1C-4EFD-8020-67D146A850E0", 14);
    public static readonly DEVPROPKEY DEVPKEY_Device_InstanceId = new("78C34FC8-104A-4ACA-9EA4-524D52996E57", 256);
    public static readonly DEVPROPKEY DEVPKEY_Device_ContainerId = new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C", 2);
    public static readonly DEVPROPKEY DEVPKEY_Device_BusReportedDeviceDesc = new("540B947E-8B40-45BC-A8A2-6A0B894CBDA2", 4);
    public static readonly DEVPROPKEY DEVPKEY_Device_IsPresent = new("540B947E-8B40-45BC-A8A2-6A0B894CBDA2", 5);

    // Windows 10/11 Bluetooth HFP / HOGP / PnP Battery Level (0..100 byte)
    public static readonly DEVPROPKEY DEVPKEY_Device_BatteryLevel = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);

    // System.Devices.Aep.IsConnected / DevNode connected status (DEVPROP_TYPE_BOOLEAN)
    public static readonly DEVPROPKEY DEVPKEY_Device_IsConnected = new("83DA6326-97A6-4088-9453-A1923F573B29", 15);

    // Bluetooth device properties
    public static readonly DEVPROPKEY DEVPKEY_Bluetooth_DeviceAddress = new("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A", 1);
    public static readonly DEVPROPKEY DEVPKEY_Bluetooth_ClassOfDevice = new("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A", 10);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string? pszFilter, char[] buffer, uint bufferLen, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_PropertyW(
        string pszDeviceInterface,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

    public static List<string> EnumerateDeviceInstanceIds(bool presentOnly = false)
    {
        var result = new List<string>();
        uint flags = presentOnly ? CM_GETIDLIST_FILTER_PRESENT : CM_GETIDLIST_FILTER_NONE;

        if (CM_Get_Device_ID_List_SizeW(out uint len, null, flags) != CR_SUCCESS || len <= 1)
            return result;

        var buf = new char[len];
        if (CM_Get_Device_ID_ListW(null, buf, len, flags) != CR_SUCCESS)
            return result;

        int start = 0;
        for (int i = 0; i < buf.Length; i++)
        {
            if (buf[i] == '\0')
            {
                if (i == start)
                    break; // double-null terminator
                result.Add(new string(buf, start, i - start));
                start = i + 1;
            }
        }

        return result;
    }

    public static bool TryLocateDevNode(string instanceId, bool includePhantom, out uint devInst)
    {
        uint flags = includePhantom ? CM_LOCATE_DEVNODE_PHANTOM : CM_LOCATE_DEVNODE_NORMAL;
        return CM_Locate_DevNodeW(out devInst, instanceId, flags) == CR_SUCCESS;
    }

    public static bool IsDevNodeStarted(uint devInst)
    {
        if (CM_Get_DevNode_Status(out uint status, out uint problem, devInst, 0) != CR_SUCCESS)
            return false;
        return (status & DN_STARTED) != 0 && problem == 0;
    }

    private static bool TryGetDevNodePropertyRaw(uint devInst, DEVPROPKEY key, out uint propType, out byte[] data)
    {
        propType = 0;
        data = Array.Empty<byte>();
        uint size = 0;
        uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out propType, null, ref size, 0);
        if (cr != CR_BUFFER_SMALL || size == 0)
            return false;

        data = new byte[size];
        cr = CM_Get_DevNode_PropertyW(devInst, ref key, out propType, data, ref size, 0);
        return cr == CR_SUCCESS;
    }

    public static byte? GetByteProperty(uint devInst, DEVPROPKEY key)
    {
        if (!TryGetDevNodePropertyRaw(devInst, key, out uint propType, out byte[] data))
            return null;
        if (propType == DEVPROP_TYPE_BYTE && data.Length >= 1)
            return data[0];
        if (propType == DEVPROP_TYPE_UINT32 && data.Length >= 4)
        {
            uint v = BitConverter.ToUInt32(data, 0);
            if (v <= 100) return (byte)v;
        }
        return null;
    }

    public static uint? GetUInt32Property(uint devInst, DEVPROPKEY key)
    {
        if (!TryGetDevNodePropertyRaw(devInst, key, out uint propType, out byte[] data))
            return null;
        if (propType == DEVPROP_TYPE_UINT32 && data.Length >= 4)
            return BitConverter.ToUInt32(data, 0);
        return null;
    }

    public static bool? GetBoolProperty(uint devInst, DEVPROPKEY key)
    {
        if (!TryGetDevNodePropertyRaw(devInst, key, out uint propType, out byte[] data))
            return null;
        if (propType == DEVPROP_TYPE_BOOLEAN && data.Length >= 1)
            return data[0] != 0;
        return null;
    }

    public static Guid? GetGuidProperty(uint devInst, DEVPROPKEY key)
    {
        if (!TryGetDevNodePropertyRaw(devInst, key, out uint propType, out byte[] data))
            return null;
        if (propType == DEVPROP_TYPE_GUID && data.Length >= 16)
        {
            var g = new Guid(data.AsSpan(0, 16));
            return g == Guid.Empty ? null : g;
        }
        return null;
    }

    public static string? GetStringProperty(uint devInst, DEVPROPKEY key)
    {
        if (!TryGetDevNodePropertyRaw(devInst, key, out uint propType, out byte[] data))
            return null;
        if (propType == DEVPROP_TYPE_STRING && data.Length >= 2)
        {
            var str = Encoding.Unicode.GetString(data).TrimEnd('\0');
            return string.IsNullOrWhiteSpace(str) ? null : str;
        }
        return null;
    }

    public static string[] GetStringListProperty(uint devInst, DEVPROPKEY key)
    {
        if (!TryGetDevNodePropertyRaw(devInst, key, out uint propType, out byte[] data))
            return Array.Empty<string>();
        if ((propType == DEVPROP_TYPE_STRING_LIST || propType == DEVPROP_TYPE_STRING) && data.Length >= 2)
        {
            var raw = Encoding.Unicode.GetString(data);
            return raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        return Array.Empty<string>();
    }

    /// <summary>
    /// Resolves the ContainerId and InstanceId for any device interface path (e.g. a HID path \\?\hid#...).
    /// </summary>
    public static (string? InstanceId, Guid? ContainerId) GetDeviceInterfaceMetadata(string deviceInterfacePath)
    {
        try
        {
            string? instanceId = GetInterfaceStringProperty(deviceInterfacePath, DEVPKEY_Device_InstanceId);
            Guid? containerId = null;

            if (!string.IsNullOrWhiteSpace(instanceId) && TryLocateDevNode(instanceId, includePhantom: true, out uint devInst))
            {
                containerId = GetGuidProperty(devInst, DEVPKEY_Device_ContainerId);
            }

            return (instanceId, containerId);
        }
        catch
        {
            return (null, null);
        }
    }

    private static string? GetInterfaceStringProperty(string interfacePath, DEVPROPKEY key)
    {
        uint size = 0;
        uint cr = CM_Get_Device_Interface_PropertyW(interfacePath, ref key, out uint propType, null, ref size, 0);
        if (cr != CR_BUFFER_SMALL || size < 2)
            return null;

        var buf = new byte[size];
        cr = CM_Get_Device_Interface_PropertyW(interfacePath, ref key, out propType, buf, ref size, 0);
        if (cr != CR_SUCCESS || propType != DEVPROP_TYPE_STRING)
            return null;

        return Encoding.Unicode.GetString(buf).TrimEnd('\0');
    }
}

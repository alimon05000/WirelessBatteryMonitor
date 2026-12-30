using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services.Providers;

/// <summary>
/// Accurately classifies wireless peripherals using Bluetooth Class of Device (CoD),
/// HID UsagePage/Usage, known Vendor/Product IDs, and device name heuristics.
/// </summary>
public static class DeviceClassifier
{
    public static DeviceType Classify(
        string? name,
        uint? bluetoothCod = null,
        ushort? hidUsagePage = null,
        ushort? hidUsage = null,
        ushort? vendorId = null,
        ushort? productId = null)
    {
        // 1. Known PlayStation / Nintendo / Xbox VID/PIDs
        if (vendorId.HasValue && productId.HasValue)
        {
            ushort vid = vendorId.Value;
            ushort pid = productId.Value;
            if (Parsers.PlayStationReportParser.IsDualShock4(vid, pid) ||
                Parsers.PlayStationReportParser.IsDualSense(vid, pid) ||
                Parsers.SwitchReportParser.IsSwitchController(vid, pid))
            {
                return DeviceType.Gamepad;
            }

            // Microsoft Xbox wireless controllers (045E:02E0, 02FD, 0B12, 0B13, 0B00, 0B05, 0B20, 0B22)
            if (vid == 0x045E && pid is 0x02E0 or 0x02FD or 0x02EA or 0x02DD or 0x0B00 or 0x0B05 or 0x0B12 or 0x0B13 or 0x0B20 or 0x0B22)
            {
                return DeviceType.Gamepad;
            }

            // ARDOR GAMING Edge Wireless headsets (3206:0861/0871/0881)
            if (vid == Parsers.RadioDongleParsers.ArdorHeadsetVid && pid is 0x0861 or 0x0871 or 0x0881)
            {
                return DeviceType.Headphones;
            }

            // Lamzu Aurora / Attack Shark / Arbiter wireless mice (373E / 37B0)
            if (vid is Parsers.RadioDongleParsers.LamzuAuroraVid1 or Parsers.RadioDongleParsers.LamzuAuroraVid2)
            {
                return DeviceType.Mouse;
            }

            // Dedicated Ajazz / EVision / Semico / SONiX wireless keyboard receivers
            if (Parsers.RadioDongleParsers.IsKnownSonixKeyboardPid(vid, pid) ||
                Parsers.RadioDongleParsers.IsSemicoKeyboardPid(vid, pid) ||
                Parsers.RadioDongleParsers.IsEvisionKeyboardPid(vid, pid) ||
                Parsers.RadioDongleParsers.IsIchipKeyboardPid(vid, pid))
            {
                return DeviceType.Keyboard;
            }

            // Dedicated Ajazz wireless mice (AJ179 V2 MAX 249A:5C2F, AJ199 Pro 320F:2275, AJ200/AJ200P 363C:*)
            if (Parsers.RadioDongleParsers.IsAjazzMousePid(vid, pid))
            {
                return DeviceType.Mouse;
            }
        }

        // 2. HID UsagePage / Usage
        if (hidUsagePage == 0x01 && hidUsage.HasValue)
        {
            switch (hidUsage.Value)
            {
                case 0x04 or 0x05: return DeviceType.Gamepad;
                case 0x02: return DeviceType.Mouse;
                case 0x06 or 0x07: return DeviceType.Keyboard;
            }
        }
        else if (hidUsagePage == 0x0D) // Digitizer / Pen
        {
            return DeviceType.Stylus;
        }

        // 3. Bluetooth Class of Device (CoD) — Bluetooth SIG Assigned Numbers
        if (bluetoothCod.HasValue && bluetoothCod.Value != 0)
        {
            uint cod = bluetoothCod.Value;
            uint majorClass = (cod >> 8) & 0x1F;
            uint minorClass = (cod >> 2) & 0x3F;

            if (majorClass == 0x05) // Peripheral
            {
                uint topBits = (minorClass >> 4) & 0x03;
                uint lowBits = minorClass & 0x0F;
                if (lowBits is 0x01 or 0x02) return DeviceType.Gamepad; // Joystick / Gamepad
                if (topBits == 0x01) return DeviceType.Keyboard;
                if (topBits == 0x02) return DeviceType.Mouse;
                if (topBits == 0x03) return DeviceType.Keyboard; // Combo keyboard+mouse
            }
            else if (majorClass == 0x04) // Audio/Video
            {
                if (minorClass is 0x01 or 0x02 or 0x06) return DeviceType.Headphones; // Headset / Hands-free / Headphones
                if (minorClass is 0x05 or 0x08) return DeviceType.Speaker; // Loudspeaker / Portable audio
            }
        }

        // 4. Friendly name classification
        if (!string.IsNullOrWhiteSpace(name))
        {
            var n = name.ToLowerInvariant();

            if (ContainsAny(n, "dualshock", "dualsense", "xbox", "controller", "gamepad", "joy-con", "joycon", "pro controller", "8bitdo", "геймпад", "контроллер"))
                return DeviceType.Gamepad;

            if (ContainsAny(n, "airpods", "buds", "earbud", "wf-1000", "wf-", "earphone", "tws", "freebuds", "pods"))
                return DeviceType.Earbuds;

            if (ContainsAny(n, "headphone", "headset", "wh-1000", "wh-", "quietcomfort", "qc35", "qc45", "arctis", "cloud", "barracuda", "blackshark", "kraken", "g733", "g pro x", "beats", "marshall", "jbl tune", "jbl live", "v9 turbo", "v9 pro", "s9 pro", "mchose v9", "mchose s9", "mchose x9", "mchose g9", "edge wireless", "hs80", "virtuoso", "void", "наушник", "гарнитур"))
                return DeviceType.Headphones;

            if (ContainsAny(n, "speaker", "boombox", "flip ", "charge ", "xtreme", "soundlink", "homepod", "колонка", "динамик", "jbl go", "jbl clip"))
                return DeviceType.Speaker;

            if (ContainsAny(n, "mouse", "mx master", "mx anywhere", "g304", "g305", "g pro", "g502", "g703", "g903", "superlight", "deathadder", "viper", "basilisk", "orochi", "naga", "aerox", "rival", "lamzu", "maya", "atlantis", "thorn", "paro", "inca", "tachi", "vxe", "darmoshark", "harpe", "keris", "gladius", "chakram", "spatha", "pulsar", "scyrox", "zaopin", "incott", "waizowl", "ninjutso", "attack shark r", "attack shark x3", "attack shark x6", "attack shark x11", "akitsu", "crdrako", "lunafury", "aj099", "aj139", "aj159", "aj179", "aj199", "aj200", "aj390", "мышь", "мышк"))
                return DeviceType.Mouse;

            if (ContainsAny(n, "keyboard", "keychron", "mx keys", "k380", "k780", "g915", "blackwidow", "huntsman", "anne pro", "aula", "f75", "f87", "f99", "f108", "ak820", "ak992", "ak980", "ak870", "ak873", "ak832", "ak816", "ak680", "ak650", "ak966", "ak510", "ak35", "ak33", "k870t", "k620t", "k685t", "ac081", "ac067", "nacodex", "ajazz", "g87", "k99", "x98", "royal kludge", "epomaker", "nuphy", "monsgeek", "akko", "weikav", "yunzii", "rainy 75", "azoth", "falchion", "клавиатур"))
                return DeviceType.Keyboard;

            if (ContainsAny(n, "pen", "stylus", "pencil", "стилус"))
                return DeviceType.Stylus;
        }

        return DeviceType.Other;
    }

    public static bool IsSystemOrAdapterName(string? name, string? instanceId)
    {
        if (!string.IsNullOrWhiteSpace(instanceId))
        {
            var id = instanceId.ToUpperInvariant();
            if (id.StartsWith(@"BTH\MS_BTHBRB") ||
                id.StartsWith(@"BTH\MS_BTHLE") ||
                id.StartsWith(@"BTH\MS_RFCOMM") ||
                id.StartsWith(@"BTH\MS_BTHPAN") ||
                id.Contains("00001101-0000-1000-8000-00805F9B34FB") || // Bluetooth Serial Port Profile (COM port)
                id.Contains("00001200-0000-1000-8000-00805F9B34FB")) // PnP Device Identification Service
            {
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            var n = name.ToLowerInvariant();
            if (ContainsAny(n,
                "bluetooth enumerator",
                "перечислитель bluetooth",
                "rfcomm protocol",
                "bluetooth adapter",
                "bluetooth usb adapter",
                "intel(r) wireless bluetooth",
                "realtek bluetooth adapter",
                "generic bluetooth radio",
                "служба идентификации устройств",
                "device identification service",
                "последовательный порт",
                "standard serial over bluetooth",
                "serial port",
                "umdf virtual",
                "vhidev",
                "bluetooth device (personal area network)"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsAny(string text, params string[] needles)
    {
        foreach (var needle in needles)
        {
            if (text.Contains(needle, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}

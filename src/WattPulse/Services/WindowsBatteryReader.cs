using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WattPulse.Services;

public sealed record RawBatteryReading(
    string DeviceName,
    uint PowerStateFlags,
    bool IsPowerOnline,
    bool IsChargingFlag,
    bool IsDischargingFlag,
    int RawSignedRateMilliwatts,
    double? ChargeRateWatts,
    double? DischargeRateWatts,
    double? RemainingWh,
    double? FullChargedWh,
    double? DesignedWh,
    double? ChargeLevelPercent,
    double? DegradationPercent,
    double? VoltageVolts,
    int? EstimatedRunTimeSeconds,
    string DeviceKey = "",
    bool IsRelative = false);

/// <summary>
/// Reads battery status directly from Windows kernel via IOCTL_BATTERY_QUERY_STATUS.
/// Unlike LibreHardwareMonitorLib 0.9.6 (which ignores BATTERY_STATUS.PowerState and relies
/// solely on signed Rate), this reader explicitly checks BATTERY_DISCHARGING / BATTERY_CHARGING flags.
/// </summary>
public sealed class WindowsBatteryReader : IDisposable
{
    private static readonly Guid GuidDevClassBattery = new("72631E54-78A4-11D0-BCF7-00AA00B7B32A");

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;

    private const uint IOCTL_BATTERY_QUERY_TAG = 0x00294040;
    private const uint IOCTL_BATTERY_QUERY_INFORMATION = 0x00294044;
    private const uint IOCTL_BATTERY_QUERY_STATUS = 0x0029404C;

    private const uint BATTERY_POWER_ON_LINE = 0x00000001;
    private const uint BATTERY_DISCHARGING = 0x00000002;
    private const uint BATTERY_CHARGING = 0x00000004;

    private const uint BATTERY_SYSTEM_BATTERY = 0x80000000;
    private const uint BATTERY_CAPACITY_RELATIVE = 0x40000000;
    private const uint BATTERY_IS_SHORT_TERM = 0x20000000;
    private const uint BATTERY_UNKNOWN_CAPACITY = 0xFFFFFFFF;
    private const uint BATTERY_UNKNOWN_VOLTAGE = 0xFFFFFFFF;
    private const uint BATTERY_UNKNOWN_TIME = 0xFFFFFFFF;
    private const int BATTERY_UNKNOWN_RATE = unchecked((int)0x80000000);

    private sealed class BatteryDevice : IDisposable
    {
        public required string DevicePath { get; init; }
        public required SafeFileHandle Handle { get; init; }
        public string Name { get; set; } = "Battery";
        public uint Tag { get; set; }
        public bool IsRelative { get; set; }
        public uint DesignedCapacity { get; set; }
        public uint FullChargedCapacity { get; set; }

        public void Dispose() => Handle.Dispose();
    }

    private readonly object _sync = new();
    private readonly List<BatteryDevice> _devices = new();
    private long _nextDiscovery;
    private bool _disposed;

    public void Initialize()
    {
        lock (_sync)
        {
            if (!_disposed) DiscoverBatteries();
        }
    }

    public IReadOnlyList<RawBatteryReading> SampleAll(bool? isAcOnline = null)
    {
        lock (_sync)
        {
            if (_disposed) return [];
            if (Environment.TickCount64 >= _nextDiscovery) DiscoverBatteries();

            for (int attempt = 0; attempt < 2; attempt++)
            {
                var readings = new List<RawBatteryReading>(_devices.Count);
                foreach (var device in _devices)
                {
                    if (!TryReadDevice(device, isAcOnline, out var reading)) break;
                    readings.Add(reading);
                }
                if (readings.Count == _devices.Count) return readings;

                // Do not return a partial pack total on transient IOCTL failure.
                AppLog.Warn("Battery read failed, refreshing the battery list.");
                if (attempt == 0) DiscoverBatteries();
            }
            return [];
        }
    }

    internal static bool IsSystemBattery(uint capabilities)
        => (capabilities & (BATTERY_SYSTEM_BATTERY | BATTERY_IS_SHORT_TERM)) == BATTERY_SYSTEM_BATTERY;

    internal static bool HasAbsoluteUnits(uint capabilities)
        => (capabilities & BATTERY_CAPACITY_RELATIVE) == 0;

    internal static double? EnergyWh(uint capacity, bool relative)
        => !relative && capacity != BATTERY_UNKNOWN_CAPACITY ? capacity / 1000.0 : null;

    /// <summary>
    /// Resolves ChargeRateWatts and DischargeRateWatts from raw BATTERY_STATUS.PowerState + signed Rate.
    /// Explicitly handles firmware/EC quirks where Rate is positive while BATTERY_DISCHARGING is set.
    /// </summary>
    public static (double? ChargeW, double? DischargeW) ResolveChargeDischargeRates(
        uint powerStateFlags,
        int rawSignedRateMilliwatts,
        bool? isAcOnlineOverride = null, bool relative = false)
    {
        if (relative || rawSignedRateMilliwatts == BATTERY_UNKNOWN_RATE) return (null, null);
        if (rawSignedRateMilliwatts == 0)
        {
            return (0.0, 0.0);
        }

        var magnitudeW = Math.Abs((double)rawSignedRateMilliwatts) / 1000.0;
        var flagOnline = isAcOnlineOverride ?? ((powerStateFlags & BATTERY_POWER_ON_LINE) != 0);
        var flagDischarging = (powerStateFlags & BATTERY_DISCHARGING) != 0;
        var flagCharging = (powerStateFlags & BATTERY_CHARGING) != 0;

        // Rule 1: Unplugged laptops can NEVER charge.
        if (!flagOnline)
        {
            return (0.0, magnitudeW);
        }

        // Rule 2: Explicit BATTERY_DISCHARGING flag (even if EC reported unsigned positive Rate!).
        if (flagDischarging && !flagCharging)
        {
            return (0.0, magnitudeW);
        }

        // Rule 3: Explicit charging direction. The energy trend independently validates it.
        if (flagCharging && !flagDischarging)
        {
            return (magnitudeW, 0.0);
        }

        // Rule 4: Both or neither flag set -> rely on signed Rate.
        return rawSignedRateMilliwatts < 0
            ? (0.0, magnitudeW)
            : (magnitudeW, 0.0);
    }

    public static string FormatPowerStateFlags(uint flags)
    {
        var parts = new List<string>(3);
        if ((flags & BATTERY_POWER_ON_LINE) != 0) parts.Add("PowerOnline");
        if ((flags & BATTERY_DISCHARGING) != 0) parts.Add("Discharging");
        if ((flags & BATTERY_CHARGING) != 0) parts.Add("Charging");
        if ((flags & 0x00000008) != 0) parts.Add("Critical");

        return parts.Count == 0
            ? $"None (0x{flags:X})"
            : $"{string.Join(" | ", parts)} (0x{flags:X})";
    }

    private void DiscoverBatteries()
    {
        CloseDevices();
        _nextDiscovery = Environment.TickCount64 + 10_000;

        var guid = GuidDevClassBattery;
        var hDevInfo = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1))
        {
            return;
        }

        try
        {
            for (uint index = 0; index < 8; index++)
            {
                var interfaceData = new SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
                };

                if (!SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref guid, index, ref interfaceData))
                {
                    break;
                }

                SetupDiGetDeviceInterfaceDetail(hDevInfo, ref interfaceData, IntPtr.Zero, 0, out var requiredSize, IntPtr.Zero);
                if (requiredSize <= 4)
                {
                    continue;
                }

                var detailBuffer = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    // cbSize for SP_DEVICE_INTERFACE_DETAIL_DATA_W is 8 on x64 and 6 on x86.
                    Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(hDevInfo, ref interfaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
                    {
                        continue;
                    }

                    var devicePath = Marshal.PtrToStringUni(IntPtr.Add(detailBuffer, 4));
                    if (string.IsNullOrWhiteSpace(devicePath))
                    {
                        continue;
                    }

                    var handle = CreateFile(
                        devicePath,
                        GENERIC_READ | GENERIC_WRITE,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        FILE_ATTRIBUTE_NORMAL,
                        IntPtr.Zero);

                    if (handle.IsInvalid)
                    {
                        handle.Dispose();
                        continue;
                    }

                    var dev = new BatteryDevice
                    {
                        DevicePath = devicePath,
                        Handle = handle
                    };

                    if (RefreshBatteryStaticInfo(dev))
                    {
                        _devices.Add(dev);
                    }
                    else
                    {
                        dev.Dispose();
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuffer);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(hDevInfo);
            if (_devices.Count > 0) _nextDiscovery = Environment.TickCount64 + 60_000;
        }
    }

    private static bool RefreshBatteryStaticInfo(BatteryDevice dev)
    {
        uint waitTimeout = 0;
        if (!DeviceIoControl(
                dev.Handle,
                IOCTL_BATTERY_QUERY_TAG,
                ref waitTimeout,
                sizeof(uint),
                out uint tag,
                sizeof(uint),
                out _,
                IntPtr.Zero) || tag == 0)
        {
            return false;
        }

        dev.Tag = tag;

        var query = new BATTERY_QUERY_INFORMATION
        {
            BatteryTag = tag,
            InformationLevel = BATTERY_QUERY_INFORMATION_LEVEL.BatteryInformation
        };

        if (!DeviceIoControl(
                dev.Handle,
                IOCTL_BATTERY_QUERY_INFORMATION,
                ref query,
                (uint)Marshal.SizeOf<BATTERY_QUERY_INFORMATION>(),
                out BATTERY_INFORMATION info,
                (uint)Marshal.SizeOf<BATTERY_INFORMATION>(),
                out _,
                IntPtr.Zero) || !IsSystemBattery(info.Capabilities)) return false;

        dev.IsRelative = !HasAbsoluteUnits(info.Capabilities);
        dev.DesignedCapacity = info.DesignedCapacity;
        dev.FullChargedCapacity = info.FullChargedCapacity;

        var nameQuery = new BATTERY_QUERY_INFORMATION
        {
            BatteryTag = tag,
            InformationLevel = BATTERY_QUERY_INFORMATION_LEVEL.BatteryDeviceName
        };

        var nameBuffer = new byte[512];
        if (DeviceIoControlBytes(
                dev.Handle,
                IOCTL_BATTERY_QUERY_INFORMATION,
                ref nameQuery,
                (uint)Marshal.SizeOf<BATTERY_QUERY_INFORMATION>(),
                nameBuffer,
                (uint)nameBuffer.Length,
                out var bytesReturned,
                IntPtr.Zero) && bytesReturned >= 2)
        {
            var rawName = System.Text.Encoding.Unicode.GetString(nameBuffer, 0, (int)bytesReturned).TrimEnd('\0').Trim();
            if (!string.IsNullOrWhiteSpace(rawName))
            {
                dev.Name = rawName;
            }
        }

        return true;
    }

    private static bool TryReadDevice(BatteryDevice dev, bool? ac, out RawBatteryReading reading)
    {
        reading = default!;

        var waitStatus = new BATTERY_WAIT_STATUS
        {
            BatteryTag = dev.Tag
        };

        if (!DeviceIoControl(
                dev.Handle,
                IOCTL_BATTERY_QUERY_STATUS,
                ref waitStatus,
                (uint)Marshal.SizeOf<BATTERY_WAIT_STATUS>(),
                out BATTERY_STATUS status,
                (uint)Marshal.SizeOf<BATTERY_STATUS>(),
                out _,
                IntPtr.Zero))
        {
            // Battery tag may have changed after sleep/resume; try refreshing tag once.
            if (!RefreshBatteryStaticInfo(dev))
            {
                return false;
            }

            waitStatus.BatteryTag = dev.Tag;
            if (!DeviceIoControl(
                    dev.Handle,
                    IOCTL_BATTERY_QUERY_STATUS,
                    ref waitStatus,
                    (uint)Marshal.SizeOf<BATTERY_WAIT_STATUS>(),
                    out status,
                    (uint)Marshal.SizeOf<BATTERY_STATUS>(),
                    out _,
                    IntPtr.Zero))
            {
                return false;
            }
        }

        var isOnline = (status.PowerState & BATTERY_POWER_ON_LINE) != 0;
        var isChargingFlag = (status.PowerState & BATTERY_CHARGING) != 0;
        var isDischargingFlag = (status.PowerState & BATTERY_DISCHARGING) != 0;

        var (chargeW, dischargeW) = ResolveChargeDischargeRates(status.PowerState, status.Rate, ac, dev.IsRelative);
        var remainingWh = EnergyWh(status.Capacity, dev.IsRelative);
        var fullWh = dev.FullChargedCapacity > 0 ? EnergyWh(dev.FullChargedCapacity, dev.IsRelative) : null;
        var designedWh = dev.DesignedCapacity > 0 ? EnergyWh(dev.DesignedCapacity, dev.IsRelative) : null;

        // Ratios are meaningful for one relative pack, but relative units are never Wh or W.
        double? levelPct = status.Capacity != BATTERY_UNKNOWN_CAPACITY
            && dev.FullChargedCapacity is > 0 and < BATTERY_UNKNOWN_CAPACITY
            ? Math.Clamp(100.0 * status.Capacity / dev.FullChargedCapacity, 0, 100)
            : null;

        double? degradationPct = fullWh.HasValue && designedWh is > 0.0
            ? Math.Clamp((1.0 - (fullWh.Value / designedWh.Value)) * 100.0, 0.0, 100.0)
            : null;

        double? voltageV = status.Voltage != BATTERY_UNKNOWN_VOLTAGE && status.Voltage > 0
            ? status.Voltage / 1000.0
            : null;

        int? estTimeSec = null;
        if (isDischargingFlag && status.Rate != BATTERY_UNKNOWN_RATE && status.Rate != 0)
        {
            var timeQuery = new BATTERY_QUERY_INFORMATION
            {
                BatteryTag = dev.Tag,
                InformationLevel = BATTERY_QUERY_INFORMATION_LEVEL.BatteryEstimatedTime,
                AtRate = status.Rate < 0 ? status.Rate : -Math.Abs(status.Rate)
            };

            if (DeviceIoControl(
                    dev.Handle,
                    IOCTL_BATTERY_QUERY_INFORMATION,
                    ref timeQuery,
                    (uint)Marshal.SizeOf<BATTERY_QUERY_INFORMATION>(),
                    out uint estimatedTime,
                    sizeof(uint),
                    out _,
                    IntPtr.Zero) && estimatedTime != BATTERY_UNKNOWN_TIME && estimatedTime > 0)
            {
                estTimeSec = (int)Math.Min(estimatedTime, int.MaxValue);
            }
        }

        reading = new RawBatteryReading(
            dev.Name,
            status.PowerState,
            isOnline,
            isChargingFlag,
            isDischargingFlag,
            status.Rate,
            chargeW,
            dischargeW,
            remainingWh,
            fullWh,
            designedWh,
            levelPct,
            degradationPct,
            voltageV,
            estTimeSec,
            $"{dev.DevicePath}:{dev.Tag}",
            dev.IsRelative);

        return true;
    }

    private void CloseDevices()
    {
        foreach (var dev in _devices)
        {
            dev.Dispose();
        }

        _devices.Clear();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseDevices();
        }
    }

    private enum BATTERY_QUERY_INFORMATION_LEVEL : uint
    {
        BatteryInformation = 0,
        BatteryDeviceName = 4,
        BatteryEstimatedTime = 3
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_QUERY_INFORMATION
    {
        public uint BatteryTag;
        public BATTERY_QUERY_INFORMATION_LEVEL InformationLevel;
        public int AtRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_INFORMATION
    {
        public uint Capabilities;
        public byte Technology;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public byte[] Reserved;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public byte[] Chemistry;
        public uint DesignedCapacity;
        public uint FullChargedCapacity;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
        public uint CriticalBias;
        public uint CycleCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_WAIT_STATUS
    {
        public uint BatteryTag;
        public uint Timeout;
        public uint PowerState;
        public uint LowCapacity;
        public uint HighCapacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_STATUS
    {
        public uint PowerState;
        public uint Capacity;
        public uint Voltage;
        public int Rate;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(
        ref Guid classGuid,
        IntPtr enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref uint lpInBuffer,
        uint nInBufferSize,
        out uint lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref BATTERY_QUERY_INFORMATION lpInBuffer,
        uint nInBufferSize,
        out BATTERY_INFORMATION lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref BATTERY_QUERY_INFORMATION lpInBuffer,
        uint nInBufferSize,
        out uint lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    private static extern bool DeviceIoControlBytes(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref BATTERY_QUERY_INFORMATION lpInBuffer,
        uint nInBufferSize,
        [Out] byte[] lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref BATTERY_WAIT_STATUS lpInBuffer,
        uint nInBufferSize,
        out BATTERY_STATUS lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);
}

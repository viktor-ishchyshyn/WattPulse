using LibreHardwareMonitor.Hardware;
using System.Reflection;
using System.IO;
using WattPulse.Models;
using WattPulse.Services;
using Xunit;

namespace WattPulse.Tests;

public sealed class HardwareTelemetryTests
{
    private static RawBatteryReading Pack(string key, double remaining, double full, double designed)
        => new(key, 3, true, false, true, -5000, 0, 5, remaining, full, designed, 50, 0, 12, 7200, key);

    [Fact]
    public void FiltersNonSystemAndShortTermBatteries()
    {
        Assert.True(WindowsBatteryReader.IsSystemBattery(0x80000000));
        Assert.False(WindowsBatteryReader.IsSystemBattery(0x20000000));
        Assert.False(WindowsBatteryReader.IsSystemBattery(0xa0000000));
        Assert.False(WindowsBatteryReader.IsSystemBattery(0));
        Assert.False(WindowsBatteryReader.HasAbsoluteUnits(0xc0000000));
        Assert.True(WindowsBatteryReader.HasAbsoluteUnits(0x80000000));
    }

    [Fact]
    public void RelativeReadingsPreservePercentWithoutFabricatingWatts()
    {
        var relative = Pack("relative", 50, 100, 150) with { IsRelative = true };
        var s = BatteryTelemetry.Aggregate([relative], default);
        Assert.Equal(50, s.BatteryLevelPercent);
        Assert.Null(s.BatteryRemainingEnergyWh);
        Assert.Null(s.BatteryChargeRateWatts);
        Assert.Null(s.BatteryDischargeRateWatts);
        Assert.Null(s.BatteryDegradationPercent);
        Assert.Equal(((double?)null, (double?)null), WindowsBatteryReader.ResolveChargeDischargeRates(3, -200, relative: true));
    }

    [Fact]
    public void AggregatesCompletePacksWithWeightedWearAndNoDoubleRuntime()
    {
        var a = Pack("a", 10, 20, 40);
        var b = Pack("b", 40, 60, 60);
        var s = BatteryTelemetry.Aggregate([a, b], default);
        Assert.Equal(62.5, s.BatteryLevelPercent);
        Assert.Equal(20, s.BatteryDegradationPercent!.Value, 8);
        Assert.Equal(10, s.BatteryDischargeRateWatts);
        Assert.Null(s.WindowsEstimatedRunTimeSeconds);
        Assert.Equal(s.BatterySetId, BatteryTelemetry.Aggregate([b, a], default).BatterySetId);
        var eta = new PowerCalculator().Compute(s, new()).EstimatedTimeToEmpty;
        Assert.Equal(TimeSpan.FromHours(5), eta);
    }

    [Fact]
    public void PartialTelemetryDoesNotMixPacksOrOverrideWindowsFallbacks()
    {
        var a = Pack("a", 10, 20, 40);
        var b = Pack("b", 40, 60, 60) with { RemainingWh = null, DischargeRateWatts = null };
        var s = BatteryTelemetry.Aggregate([a, b], new(false, 65, 5400));
        Assert.Null(s.BatteryRemainingEnergyWh);
        Assert.Null(s.BatteryChargeRateWatts);
        Assert.Null(s.BatteryDischargeRateWatts);
        Assert.False(s.IsAcOnline);
        Assert.Equal(65, s.BatteryLevelPercent);
        Assert.Equal(5400, s.WindowsEstimatedRunTimeSeconds);
        Assert.NotEqual(s.BatterySetId, BatteryTelemetry.Aggregate([a], default).BatterySetId);
    }

    [Fact]
    public void DirectionFlagsAndUnknownRateAreDistinct()
    {
        var unknown = WindowsBatteryReader.ResolveChargeDischargeRates(3, int.MinValue);
        Assert.Null(unknown.ChargeW);
        Assert.Null(unknown.DischargeW);
        var zero = WindowsBatteryReader.ResolveChargeDischargeRates(1, 0);
        Assert.Equal(0, zero.ChargeW);
        Assert.Equal(0, zero.DischargeW);
        Assert.Equal(17, WindowsBatteryReader.ResolveChargeDischargeRates(5, -17000).ChargeW);
        Assert.Equal(17, WindowsBatteryReader.ResolveChargeDischargeRates(5, 17000, false).DischargeW);
        Assert.Equal(17, WindowsBatteryReader.ResolveChargeDischargeRates(7, -17000).DischargeW);
    }

    [Fact]
    public void PackageSelectionRejectsPartialSensorsAndRecoversOnReappearance()
    {
        Assert.Null(HardwareMonitorService.SelectPackage([("CPU Cores", 10), ("CPU Memory", 5)], true));
        Assert.Null(HardwareMonitorService.SelectPackage([("GPU Core", 10), ("GPU SoC", 5)], false));
        Assert.Null(HardwareMonitorService.SelectPackage([("CPU Package", 0), ("Package", float.NaN)], true));
        Assert.Equal(12, HardwareMonitorService.SelectPackage([("Package", 12), ("CPU Package", null)], true)!.Value.Watts);
        Assert.Equal(15, HardwareMonitorService.SelectPackage([("Package", 12), ("CPU Package", 15)], true)!.Value.Watts);
        Assert.Null(HardwareMonitorService.SelectPackage([("GPU Package", null)], false));
        Assert.Equal(0, HardwareMonitorService.SelectPackage([("GPU Package", 0)], false)!.Value.Watts);
        Assert.Equal(42, HardwareMonitorService.SelectPackage([("GPU Package", 42)], false)!.Value.Watts);
    }

    public class BrokenDevice : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new IOException("Sensor unavailable");
    }

    [Fact]
    public void FailedDeviceUpdateIsNotUsableAsFreshData()
    {
        var broken = DispatchProxy.Create<IHardware, BrokenDevice>();
        Assert.False(HardwareMonitorService.TryUpdateRecursive(broken));
    }

    [Theory]
    [InlineData(HardwareType.GpuNvidia, "NVIDIA GeForce RTX 3050 Laptop GPU", true)]
    [InlineData(HardwareType.GpuIntel, "Intel(R) UHD Graphics", false)]
    [InlineData(HardwareType.GpuIntel, "Intel(R) Iris(R) Xe Graphics", false)]
    [InlineData(HardwareType.GpuIntel, "Intel(R) Arc(TM) Graphics", false)]
    [InlineData(HardwareType.GpuIntel, "Intel(R) Arc(TM) 140V GPU", false)]
    [InlineData(HardwareType.GpuIntel, "Intel Arc A770", true)]
    [InlineData(HardwareType.GpuIntel, "Intel(R) Arc(TM) A770 Graphics", true)]
    [InlineData(HardwareType.GpuIntel, "Intel(R) Arc(TM) Pro A60", true)]
    [InlineData(HardwareType.GpuIntel, "Intel(R) Arc(TM) A370M Graphics", true)]
    [InlineData(HardwareType.GpuIntel, "Intel(R) Arc(TM) B580 Graphics", true)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon(TM) Graphics", false)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon 780M Graphics", false)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon 680M", false)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon 890M Graphics", false)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon Vega 8 Graphics", false)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon RX 6600M", true)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon RX 7900 XTX", true)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon RX Vega 64", true)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon Pro W6800", true)]
    public void ClassifiesDiscreteAndIntegratedGpusAccurately(HardwareType type, string name, bool expectedDiscrete)
    {
        Assert.Equal(expectedDiscrete, HardwareMonitorService.IsDiscreteGpu(type, name));
    }
}

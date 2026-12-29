using WattPulse.Services;
using Xunit;
using Xunit.Abstractions;

namespace WattPulse.Tests;

public sealed class HardwareMonitorSmokeTests
{
    private readonly ITestOutputHelper _output;

    public HardwareMonitorSmokeTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void HardwareMonitorService_SamplesWithoutThrowingAndReportsDiagnostics()
    {
        using var service = new HardwareMonitorService();
        service.Initialize();

        var snapshot = service.Sample();
        var diagnostics = service.GetDiagnostics();

        _output.WriteLine($"Admin={service.IsAdministrator}, PawnIO={service.IsPawnIoInstalled} ({service.PawnIoVersion}), InitErr={service.InitializationError}");
        _output.WriteLine($"AC={snapshot.IsAcOnline}, CPU={snapshot.CpuPowerWatts} ({snapshot.CpuSensorSource}), GPU={snapshot.GpuPowerWatts} ({snapshot.GpuSensorSource})");
        _output.WriteLine($"BatCharge={snapshot.BatteryChargeRateWatts}W, BatDischarge={snapshot.BatteryDischargeRateWatts}W, Level={snapshot.BatteryLevelPercent}%, RemWh={snapshot.BatteryRemainingEnergyWh}, FullWh={snapshot.BatteryFullChargedEnergyWh}");

        foreach (var d in diagnostics)
        {
            _output.WriteLine($"  [{d.HardwareType}] {d.HardwareName} | {d.SensorType} | {d.SensorName} = {d.ValueDisplay}");
        }

        Assert.Null(service.InitializationError);
        Assert.NotNull(snapshot);
    }
}

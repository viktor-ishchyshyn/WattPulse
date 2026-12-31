using WattPulse.Services;
using WattPulse.Models;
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

        if (Environment.GetEnvironmentVariable("WATTPULSE_VERIFY_LAPTOP") == "1")
        {
            Assert.True(snapshot.GpuPowerWatts >= 0);
            Assert.True(snapshot.BatteryRemainingEnergyWh > 0);
            Assert.True(snapshot.BatteryFullChargedEnergyWh > 0);
            Assert.NotNull(snapshot.IsAcOnline);
            Assert.NotNull(snapshot.BatteryChargeRateWatts);
            Assert.NotNull(snapshot.BatteryDischargeRateWatts);
            Assert.NotNull(new StartupService().Refresh()); // Read only. Does not register a task.
            if (service.IsAdministrator && service.IsPawnIoInstalled)
            {
                Thread.Sleep(1500);
                Assert.True(service.Sample().CpuPowerWatts > 0);
            }
        }

        Assert.Null(service.InitializationError);
        Assert.True(snapshot.IsAcOnline.HasValue || snapshot.BatteryLevelPercent.HasValue ||
                    snapshot.IsCpuSensorAvailable || snapshot.IsGpuSensorAvailable,
            "No usable hardware or operating system power status was read.");
        if (snapshot.BatteryLevelPercent is { } level) Assert.InRange(level, 0, 100);
        if (snapshot.IsCpuSensorAvailable) Assert.True(snapshot.CpuPowerWatts > 0);
        if (snapshot.IsGpuSensorAvailable) Assert.True(snapshot.GpuPowerWatts >= 0);
        var status = new PowerCalculator().Compute(snapshot, new AppConfig());
        if (!snapshot.IsCpuSensorAvailable && snapshot.IsAcOnline == true)
            Assert.Null(status.PdInputWatts);
        if (snapshot.BatteryDischargeRateWatts is null && snapshot.BatteryChargeRateWatts is null)
            Assert.Null(status.NetBatteryWatts);
        if (snapshot.BatteryRemainingEnergyWh is not null)
            Assert.Contains(diagnostics, entry => entry.SensorName == "Remaining Capacity");
    }
}

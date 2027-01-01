using WattPulse.Models;

namespace WattPulse.Services;

internal static class BatteryTelemetry
{
    public static HardwareSnapshot Aggregate(IReadOnlyList<RawBatteryReading> packs, SystemPowerInfo system)
    {
        if (packs.Count == 0)
            return new HardwareSnapshot
            {
                IsAcOnline = system.IsAcOnline,
                BatteryLevelPercent = system.BatteryLifePercent,
                WindowsEstimatedRunTimeSeconds = system.BatteryLifeTimeSeconds
            };

        // Each total requires a complete set of comparable units. Do not mix relative
        // capacities with Wh, or combine a partial numerator with a full denominator.
        double? Sum(Func<RawBatteryReading, double?> select)
        {
            double total = 0;
            foreach (var b in packs)
            {
                if (b.IsRelative || select(b) is not { } value || !double.IsFinite(value) || value < 0)
                    return null;
                total += value;
            }
            return total;
        }

        var remaining = Sum(b => b.RemainingWh);
        var full = Sum(b => b.FullChargedWh);
        var design = Sum(b => b.DesignedWh);
        var charge = Sum(b => b.ChargeRateWatts);
        var discharge = Sum(b => b.DischargeRateWatts);
        var available = charge.HasValue && discharge.HasValue;
        var charging = packs.Any(b => b.IsChargingFlag);
        var discharging = packs.Any(b => b.IsDischargingFlag);
        var single = packs.Count == 1 ? packs[0] : null;
        var combinedFlags = packs.Aggregate(0u, (acc, b) => acc | b.PowerStateFlags);
        int? rawSignedRate = packs.All(b => b.RawSignedRateMilliwatts != int.MinValue)
            ? packs.Sum(b => b.RawSignedRateMilliwatts)
            : single?.RawSignedRateMilliwatts;

        return new HardwareSnapshot
        {
            IsAcOnline = system.IsAcOnline ?? packs.Any(b => b.IsPowerOnline),
            BatterySetId = string.Join("|", packs.Select(b => b.DeviceKey).Order(StringComparer.Ordinal)),
            BatteryDirectionHint = charging == discharging ? BatteryFlowState.Unknown :
                charging ? BatteryFlowState.Charging : BatteryFlowState.Discharging,
            BatteryChargeRateWatts = available ? charge : null,
            BatteryDischargeRateWatts = available ? discharge : null,
            BatteryRemainingEnergyWh = remaining,
            BatteryFullChargedEnergyWh = full,
            BatteryLevelPercent = remaining.HasValue && full > 0
                ? Math.Clamp(100 * remaining.Value / full.Value, 0, 100)
                : single?.ChargeLevelPercent ?? system.BatteryLifePercent,
            BatteryDegradationPercent = full > 0 && design > 0
                ? Math.Clamp(100 * (1 - full.Value / design.Value), 0, 100) : null,
            BatteryPowerStateFlags = combinedFlags,
            BatteryRawSignedRateMilliwatts = rawSignedRate,
            BatteryVoltageVolts = single?.VoltageVolts,
            WindowsEstimatedRunTimeSeconds = system.BatteryLifeTimeSeconds ?? single?.EstimatedRunTimeSeconds
        };
    }
}

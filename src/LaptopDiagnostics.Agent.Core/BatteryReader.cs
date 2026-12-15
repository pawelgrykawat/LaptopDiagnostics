using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public sealed record Battery(
    HardwareReading<string> Manufacturer, HardwareReading<string> DeviceName, HardwareReading<string> Chemistry,
    HardwareReading<int> Design, HardwareReading<int> Full, HardwareReading<int> Remaining,
    HardwareReading<bool> Relative, HardwareReading<double> Health, HardwareReading<int> Cycles,
    HardwareReading<int> Voltage, HardwareReading<bool> Online, HardwareReading<bool> Charging,
    HardwareReading<bool> Discharging);

public sealed record BatteryReport(IReadOnlyList<Battery> Batteries, IReadOnlyList<HardwareReading<int>> Estimates,
    IReadOnlyList<HardwareReading<bool>> Problems);

public sealed class BatteryReader(ICimSource source)
{
    private const string Static = "BatteryStaticData", Full = "BatteryFullChargedCapacity",
        Cycles = "BatteryCycleCount", Status = "BatteryStatus", Win32 = "Win32_Battery";

    public async Task<BatteryReport> ReadAsync(CancellationToken token = default)
    {
        var queries = new Dictionary<string, CimQuery>();
        async Task Query(string type, params string[] fields) =>
            queries[type] = await CimQuery.ReadAsync(source, type, ["InstanceName", .. fields], token, @"root\WMI")
                .ConfigureAwait(false);

        await Query(Static, "DesignedCapacity", "ManufactureName", "DeviceName", "Chemistry", "Capabilities").ConfigureAwait(false);
        await Query(Full, "FullChargedCapacity").ConfigureAwait(false);
        await Query(Cycles, "CycleCount").ConfigureAwait(false);
        await Query(Status, "RemainingCapacity", "PowerOnline", "Charging", "Discharging", "Voltage").ConfigureAwait(false);
        var win = await CimQuery.ReadAsync(source, Win32, ["EstimatedChargeRemaining"], token).ConfigureAwait(false);

        // Only the WMI providers share InstanceName. Never join Win32 estimates by position.
        var keys = queries.Values.SelectMany(q => q.Rows)
            .Select(r => r.Text("WMI", "InstanceName").Value).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var batteries = new List<Battery>();
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            CimRow Match(string type)
            {
                var query = queries[type];
                var matches = query.Rows.Where(r => string.Equals(r.Text(type, "InstanceName").Value,
                    key, StringComparison.OrdinalIgnoreCase)).ToArray();
                return matches.Length == 1 ? matches[0] : new CimRow(new Dictionary<string, CimProperty>())
                    { Error = query.Error, Unmatched = true };
            }

            var info = Match(Static);
            var status = Match(Status);
            var design = info.Number(Static, "DesignedCapacity");
            var full = Match(Full).Number(Full, "FullChargedCapacity");
            var flags = info.Counter(Static, "Capabilities");
            var relative = flags.Status switch
            {
                ReadingStatus.Ok => HardwareReading<bool>.Ok(flags.Source, (flags.Value & 0x40000000) != 0),
                ReadingStatus.AccessDenied => HardwareReading<bool>.AccessDenied(flags.Source),
                ReadingStatus.Failed => HardwareReading<bool>.Failed(flags.Source, flags.ErrorMessage!),
                _ => HardwareReading<bool>.NotAvailable(flags.Source, reason: flags.UnavailableReason!.Value)
            };
            var health = HardwareReading<double>.NotAvailable("WMI FullChargedCapacity / DesignedCapacity");
            if (relative.TryGetValue(out bool scaled) && !scaled &&
                design.TryGetValue(out int d) && full.TryGetValue(out int f))
            {
                double percent = 100d * f / d;
                health = HardwareReading<double>.Ok(health.Source, percent,
                    quality: percent > 100 ? QualityReason.OutOfRange : QualityReason.None);
            }
            var cycles = Match(Cycles).Number(Cycles, "CycleCount", allowZero: true);
            if (cycles.TryGetValue(out int count) && count == 0)
                cycles = HardwareReading<int>.NotAvailable(cycles.Source, cycles.RawValue, NotAvailableReason.CyclesNotReported);
            batteries.Add(new(info.Text(Static, "ManufactureName"), info.Text(Static, "DeviceName"),
                info.Chemistry(Static), design, full, status.Number(Status, "RemainingCapacity", true), relative,
                health, cycles, status.Number(Status, "Voltage"),
                status.Flag(Status, "PowerOnline"), status.Flag(Status, "Charging"), status.Flag(Status, "Discharging")));
        }
        queries[Win32] = win;
        var problems = queries.Select(pair => pair.Value.Problem<bool>(pair.Key)).OfType<HardwareReading<bool>>().ToList();
        if (queries.Any(q => q.Key != Win32 && q.Value.Rows.Any(row => !row.Text(q.Key, "InstanceName").TryGetValue(out _))))
            problems.Add(HardwareReading<bool>.NotAvailable("WMI InstanceName"));
        return new(batteries, win.Rows.Select(r => r.Number(Win32, "EstimatedChargeRemaining", true)).ToArray(), problems);
    }
}

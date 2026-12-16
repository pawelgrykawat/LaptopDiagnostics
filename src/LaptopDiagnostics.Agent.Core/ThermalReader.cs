using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public sealed record ThermalZone(string Source, IReadOnlyList<HardwareReading<double>> Samples);

public sealed class ThermalReader(ICimSource source, TimeProvider? clock = null)
{
    public const string Perf = "Win32_PerfFormattedData_Counters_ThermalZoneInformation";
    public const string Acpi = "MSAcpi_ThermalZoneTemperature";

    public Task<IReadOnlyList<ThermalZone>> ReadAsync(IProgress<int>? progress, CancellationToken token) =>
        SampleAsync(3, progress, token);

    public async Task<IReadOnlyList<HardwareReading<double>>> SnapshotAsync(CancellationToken token) =>
        (await SampleAsync(1, null, token).ConfigureAwait(false)).SelectMany(z => z.Samples).ToArray();

    private async Task<IReadOnlyList<ThermalZone>> SampleAsync(int count, IProgress<int>? progress, CancellationToken token)
    {
        var time = clock ?? TimeProvider.System;
        var samples = new Dictionary<(string Type, string Key), List<HardwareReading<double>>>();
        var interval = TimeSpan.FromSeconds(2);
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var start = time.GetTimestamp();
            progress?.Report(i + 1);
            await Collect(Perf, "Name", ["HighPrecisionTemperature", "Temperature"], ICimSource.DefaultNamespace);
            await Collect(Acpi, "InstanceName", ["CurrentTemperature"], @"root\WMI");
            var delay = interval - time.GetElapsedTime(start);
            if (i + 1 < count && delay > TimeSpan.Zero)
                await Task.Delay(delay, time, token).ConfigureAwait(false);
        }

        token.ThrowIfCancellationRequested();
        return samples.Select(pair => new ThermalZone(pair.Key.Type, MarkConstant(pair.Value))).ToArray();

        async Task Collect(string type, string key, string[] fields, string ns)
        {
            var query = await CimQuery.ReadAsync(source, type, [key, .. fields], token, ns).ConfigureAwait(false);
            if (query.Rows.Count == 0)
                Add("", query.Problem<double>(type) ?? HardwareReading<double>.NotAvailable(type,
                    reason: NotAvailableReason.NoInstance));
            int index = 0;
            foreach (var row in query.Rows)
            {
                string name = row.Text(type, key).Value ?? $"#{++index}";
                var raw = row.Number(type, fields[0], true);
                bool fallback = type == Perf && raw.Status == ReadingStatus.NotAvailable;
                if (fallback) raw = row.Number(type, fields[1], true);
                if (raw.TryGetValue(out int kelvin))
                    Add(name, Temperature(raw.Source, kelvin, fallback));
                else
                    Add(name, raw.Status switch
                    {
                        ReadingStatus.AccessDenied => HardwareReading<double>.AccessDenied(raw.Source),
                        ReadingStatus.Failed => HardwareReading<double>.Failed(raw.Source, raw.ErrorMessage!),
                        _ => HardwareReading<double>.NotAvailable(raw.Source, reason: raw.UnavailableReason!.Value)
                    });
            }

            void Add(string name, HardwareReading<double> reading)
            {
                if (!samples.TryGetValue((type, name), out var list)) samples[(type, name)] = list = [];
                list.Add(reading);
            }
        }
    }

    public static HardwareReading<double> Temperature(string source, int raw, bool wholeKelvin)
    {
        double c = Math.Round(raw / (wholeKelvin ? 1d : 10d) - 273.15, 2);
        return HardwareReading<double>.Ok(source, c,
            quality: c is < 0 or > 110 ? QualityReason.OutOfRange : QualityReason.None);
    }

    public static IReadOnlyList<HardwareReading<double>> MarkConstant(IReadOnlyList<HardwareReading<double>> samples)
    {
        if (samples.Count != 3 || !samples.All(s => s.TryGetValue(out double c) && c == samples[0].Value))
            return samples;
        return samples.Select(s => HardwareReading<double>.Ok(s.Source, s.Value,
            quality: s.QualityReason | QualityReason.ConstantOverSamples)).ToArray();
    }
}

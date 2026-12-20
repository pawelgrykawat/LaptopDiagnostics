using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public sealed class ReportSession(AgentInfo agent, bool administrator, bool network)
{
    private DeviceInventory? inventory;
    private Diagnostics? diagnostics;
    private BenchmarkReport benchmarks = new(BenchmarkRunStatus.NotRun, []);
    private byte[]? snapshot;
    private string? name;
    public string? SavedPath { get; private set; }
    public bool CanSave => inventory != null;
    public bool CanSend => SavedPath != null && snapshot != null;

    internal byte[] VerifiedBytes()
    {
        if (SavedPath == null || snapshot == null) throw new InvalidOperationException();
        new ReportFiles().Verify(SavedPath, snapshot);
        return snapshot;
    }

    public void BeginRead()
    {
        inventory = null;
        diagnostics = null;
        Invalidate();
    }

    public void SetDevice(DeviceInventory data, Diagnostics readings)
    {
        inventory = data;
        diagnostics = readings;
        Invalidate();
    }

    public void SetBenchmarks(BenchmarkReport results)
    {
        benchmarks = results;
        Invalidate();
    }

    private void Invalidate()
    {
        snapshot = null;
        SavedPath = null;
    }

    public static AgentMedium Medium(DiskInventory disks, bool network)
    {
        if (network || disks.AgentDisk == AgentDiskStatus.NotApplicable) return AgentMedium.Network;
        var disk = disks.Disks.Items.FirstOrDefault(d => d.Role == DiskRole.AgentDisk);
        if (disk == null || !disk.BusType.TryGetValue(out int bus)) return AgentMedium.Unknown;
        return bus switch
        {
            7 => AgentMedium.Usb,
            3 or 8 or 10 or 11 or 17 => AgentMedium.Internal,
            _ => AgentMedium.Unknown
        };
    }

    public static string FileName(DiagnosticReport report)
    {
        var device = report.Inventory.Device;
        string label = Regex.Replace($"{device.Manufacturer.Value}-{device.Model.Value}", @"[^\p{L}\d._-]+", "-");
        label = label[..Math.Min(40, label.Length)].Trim('.', '-');
        if (label.Length == 0) label = "unknown";
        string stamp = report.CreatedAtUtc.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return $"LD_{stamp}_{label}_{report.ReportId.ToString("N")[..8]}.json";
    }

    // One UI operation at a time. Retries reuse the frozen bytes even if a source collection changes.
    public string Save(string directory, ReportFiles? files = null)
    {
        if (inventory == null || diagnostics == null) throw new InvalidOperationException();
        if (snapshot == null)
        {
            var report = ReportPrivacy.Current().Protect(new(DiagnosticReport.CurrentSchema,
                Guid.CreateVersion7(), DateTimeOffset.UtcNow, agent, new(administrator, Medium(inventory.Disks, network)),
                inventory, diagnostics, benchmarks));
            name = FileName(report);
            snapshot = JsonSerializer.SerializeToUtf8Bytes(report, ReportJsonContext.Default.DiagnosticReport);
        }
        files ??= new();
        if (SavedPath != null)
        {
            files.Verify(SavedPath, snapshot);
            return SavedPath;
        }
        string path = Path.Combine(directory, name!);
        files.Write(path, snapshot);
        return SavedPath = path;
    }
}

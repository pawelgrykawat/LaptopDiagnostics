namespace LaptopDiagnostics.Contracts;

public sealed record Battery(
    HardwareReading<string> Manufacturer, HardwareReading<string> DeviceName, HardwareReading<string> Chemistry,
    HardwareReading<int> Design, HardwareReading<int> Full, HardwareReading<int> Remaining,
    HardwareReading<bool> Relative, HardwareReading<double> Health, HardwareReading<int> Cycles,
    HardwareReading<int> Voltage, HardwareReading<bool> Online, HardwareReading<bool> Charging,
    HardwareReading<bool> Discharging);

public sealed record BatteryReport(IReadOnlyList<Battery> Batteries, IReadOnlyList<HardwareReading<int>> Estimates,
    IReadOnlyList<HardwareReading<bool>> Problems);

public sealed record DiskHealth(PhysicalDisk Disk, HardwareReading<NvmeLog>? Smart,
    HardwareReading<IReadOnlyDictionary<string, HardwareReading<ulong>>> Storage);

public sealed record ThermalZone(string Source, IReadOnlyList<HardwareReading<double>> Samples);

[Flags]
public enum CriticalWarning : byte
{
    None = 0, SpareLow = 1, Temperature = 2, Reliability = 4, ReadOnly = 8,
    BackupFailed = 16, PersistentMemory = 32, Reserved6 = 64, Reserved7 = 128
}

public readonly record struct DataUnits(UInt128 Count)
{
    // Preserve all 128 bits. The scaled result can exceed UInt128 even for a valid counter.
    public UInt128? Bytes => Count <= UInt128.MaxValue / 512_000 ? Count * 512_000 : null;
}

public sealed record NvmeLog(CriticalWarning Warning, HardwareReading<double> Celsius,
    byte Spare, byte SpareThreshold, byte Used, DataUnits Read, DataUnits Written,
    UInt128 Hours, UInt128 Cycles, UInt128 UnsafeShutdowns, UInt128 MediaErrors, UInt128 ErrorEntries)
{
    public const string Source = "NVMe SMART 02h";
}

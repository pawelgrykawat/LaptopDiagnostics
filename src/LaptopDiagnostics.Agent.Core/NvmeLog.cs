using System.Buffers.Binary;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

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

    // NVM Express Base Specification 2.2, SMART / Health Information (02h), fig. 207.
    // https://learn.microsoft.com/windows/win32/api/nvme/ns-nvme-nvme_health_info_log
    public static HardwareReading<NvmeLog> Parse(ReadOnlySpan<byte> page)
    {
        if (page.Length < 512 || !page[..512].ContainsAnyExcept((byte)0) || !page[..512].ContainsAnyExcept((byte)255))
            return HardwareReading<NvmeLog>.Failed(Source, "Invalid SMART page.");

        ushort k = BinaryPrimitives.ReadUInt16LittleEndian(page[1..]);
        double c = Math.Round(k - 273.15, 2);
        var temperature = k == 0 ? HardwareReading<double>.NotAvailable(Source)
            : HardwareReading<double>.Ok(Source, c, quality: c is < 0 or > 110 ? QualityReason.OutOfRange : QualityReason.None);
        return HardwareReading<NvmeLog>.Ok(Source, new((CriticalWarning)page[0], temperature,
            page[3], page[4], page[5], new(Counter(page, 32)), new(Counter(page, 48)),
            Counter(page, 128), Counter(page, 112), Counter(page, 144), Counter(page, 160), Counter(page, 176)));
    }

    private static UInt128 Counter(ReadOnlySpan<byte> page, int offset) =>
        BinaryPrimitives.ReadUInt128LittleEndian(page[offset..]);
}

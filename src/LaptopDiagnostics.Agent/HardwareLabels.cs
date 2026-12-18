using LaptopDiagnostics.Contracts;
using LaptopDiagnostics.Agent.Core;

namespace LaptopDiagnostics.Agent;

internal static class HardwareLabels
{
    // DMTF DSP0134 v3.8.0, section 7.18.2, table 77, Memory Device — Type.
    public static string MemoryType(int code) => code switch
    {
        1 => "Inny typ", 2 => "Nieznany typ (kod 2)", 3 => "DRAM", 4 => "EDRAM",
        5 => "VRAM", 6 => "SRAM", 7 => "RAM", 8 => "ROM", 9 => "Flash", 10 => "EEPROM",
        11 => "FEPROM", 12 => "EPROM", 13 => "CDRAM", 14 => "3DRAM", 15 => "SDRAM",
        16 => "SGRAM", 17 => "RDRAM", 18 => "DDR", 19 => "DDR2", 20 => "DDR2 FB-DIMM",
        24 => "DDR3", 25 => "FBD2", 26 => "DDR4", 27 => "LPDDR", 28 => "LPDDR2",
        29 => "LPDDR3", 30 => "LPDDR4", 31 => "Logiczna pamięć nieulotna",
        32 => "HBM", 33 => "HBM2", 34 => "DDR5", 35 => "LPDDR5", 36 => "HBM3",
        _ => $"Nieznany typ (kod {code})"
    };

    // Microsoft Learn: https://learn.microsoft.com/windows-hardware/drivers/storage/msft-physicaldisk
    public static string DiskMedia(int code) => code switch
    {
        0 => "Nieokreślony", 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => $"Kod {code}"
    };

    public static string DiskBus(int code) => code switch
    {
        0 => "Nieznana", 1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "IEEE 1394", 5 => "SSA",
        6 => "Fibre Channel", 7 => "USB", 8 => "RAID", 9 => "iSCSI", 10 => "SAS", 11 => "SATA",
        12 => "SD", 13 => "MMC", 15 => "Wirtualna (plik)", 16 => "Storage Spaces", 17 => "NVMe",
        _ => $"Kod {code}"
    };

    public static string DiskHealth(int code) => code switch
    {
        0 => "Sprawny", 1 => "Ostrzeżenie", 2 => "Niesprawny", 5 => "Nieznany", _ => $"Kod {code}"
    };

    public static string DiskRoleLabel(DiskRole role) => role switch
    {
        DiskRole.Internal => "Wewnętrzny", DiskRole.ExternalUsb => "Zewnętrzny USB",
        DiskRole.AgentDisk => "Nośnik agenta", _ => "Nie ustalono"
    };

    public static string AgentDisk(AgentDiskStatus status) => status switch
    {
        AgentDiskStatus.Identified => "Wskazany na liście dysków",
        AgentDiskStatus.NotApplicable => "Nie dotyczy (ścieżka sieciowa)",
        _ => "Nie ustalono"
    };

    public static string GraphicsKind(GraphicsAdapterKind kind) => kind switch
    {
        GraphicsAdapterKind.Physical => "Fizyczna (heurystyka)",
        GraphicsAdapterKind.VirtualOrSoftware => "Wirtualna lub programowa (heurystyka)",
        _ => "Nie ustalono"
    };
}

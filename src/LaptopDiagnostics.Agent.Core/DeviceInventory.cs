using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public sealed record DeviceInventory(
    SystemIdentity Device, DeviceIdentifiers Identifiers, WindowsDetails Windows,
    InventorySection<ProcessorDetails> Processors, MemoryDetails Memory,
    InventorySection<GraphicsAdapter> Graphics, DiskInventory Disks);

public sealed record DeviceIdentifiers(HardwareReading<string> SerialNumber, HardwareReading<string> SmbiosUuid);

public sealed record WindowsDetails(
    HardwareReading<string> Caption, HardwareReading<string> Version,
    HardwareReading<string> BuildNumber, HardwareReading<string> OSArchitecture);

public sealed record ProcessorDetails(
    HardwareReading<string> Name, HardwareReading<string> Manufacturer,
    HardwareReading<int> NumberOfCores, HardwareReading<int> NumberOfLogicalProcessors,
    HardwareReading<int> MaxClockSpeed);

public sealed record InventorySection<T>(IReadOnlyList<T> Items, string? ErrorMessage, HardwareReading<bool>? Problem = null)
{
    public ReadingStatus Status => Problem?.Status ?? (ErrorMessage is not null ? ReadingStatus.Failed
        : Items.Count == 0 ? ReadingStatus.NotAvailable
        : ReadingStatus.Ok);
}

public sealed record MemoryDetails(
    InventorySection<MemoryModule> Modules, HardwareReading<MemoryCapacity> ModuleTotal,
    MemoryCapacity? PartialModuleTotal, HardwareReading<MemoryCapacity> SystemVisible);

public sealed record MemoryModule(
    HardwareReading<MemoryCapacity> Capacity, HardwareReading<string> DeviceLocator,
    HardwareReading<string> BankLabel, HardwareReading<int> ConfiguredClockSpeed,
    HardwareReading<int> Speed, HardwareReading<string> Manufacturer,
    HardwareReading<string> PartNumber, HardwareReading<int> SMBIOSMemoryType);

public sealed record MemoryCapacity(ulong Bytes);

public enum GraphicsAdapterKind { Physical, VirtualOrSoftware, Undetermined }

public sealed record GraphicsAdapter(
    HardwareReading<string> Name, HardwareReading<string> AdapterCompatibility,
    HardwareReading<string> DriverVersion, HardwareReading<string> PnpDeviceId,
    HardwareReading<string> VideoProcessor, GraphicsAdapterKind Kind);

public enum DiskRole { Internal, ExternalUsb, AgentDisk, Undetermined }
public enum AgentDiskStatus { Identified, NotApplicable, Undetermined }

public sealed record PhysicalDisk(
    HardwareReading<string> DeviceId, HardwareReading<string> FriendlyName, HardwareReading<string> Model,
    HardwareReading<int> MediaType, HardwareReading<int> BusType, HardwareReading<MemoryCapacity> Size,
    HardwareReading<int> HealthStatus, DiskRole Role);

public sealed record DiskInventory(InventorySection<PhysicalDisk> Disks, AgentDiskStatus AgentDisk);

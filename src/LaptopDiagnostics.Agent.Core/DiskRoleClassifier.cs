using LaptopDiagnostics.Contracts;
namespace LaptopDiagnostics.Agent.Core;

public static class DiskRoleClassifier
{
    // MSFT_PhysicalDisk BusType values:
    // https://learn.microsoft.com/windows-hardware/drivers/storage/msft-physicaldisk
    private const int UsbBus = 7;

    public static DiskRole Classify(int? busType, bool isAgentDisk) => isAgentDisk
        ? DiskRole.AgentDisk
        : busType switch
        {
            UsbBus => DiskRole.ExternalUsb,
            null or 0 => DiskRole.Undetermined,
            _ => DiskRole.Internal
        };
}

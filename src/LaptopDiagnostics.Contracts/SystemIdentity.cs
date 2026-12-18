namespace LaptopDiagnostics.Contracts;

public sealed record SystemIdentity(
    HardwareReading<string> Manufacturer,
    HardwareReading<string> Model,
    HardwareReading<string> SystemFamily);

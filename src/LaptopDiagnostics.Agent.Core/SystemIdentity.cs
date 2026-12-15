using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public sealed record SystemIdentity(
    HardwareReading<string> Manufacturer,
    HardwareReading<string> Model,
    HardwareReading<string> SystemFamily);

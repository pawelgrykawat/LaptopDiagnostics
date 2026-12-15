namespace LaptopDiagnostics.Contracts;

public enum ReadingStatus
{
    NotAvailable,
    Ok,
    Failed,
    AccessDenied
}

public enum NotAvailableReason { MissingValue, NoInstance, SourceNotSupported, Excluded, CyclesNotReported, EmptyCounters, AmbiguousInstance }
public enum ReadingQuality { Normal, Suspect }
[Flags]
public enum QualityReason { None = 0, ConstantOverSamples = 1, OutOfRange = 2 }

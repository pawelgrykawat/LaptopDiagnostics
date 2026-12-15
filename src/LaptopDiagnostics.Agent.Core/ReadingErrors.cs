using System.ComponentModel;
using System.Management;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public static class ReadingErrors
{
    public static HardwareReading<T> From<T>(string source, Exception error) where T : notnull
    {
        if (error is UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 } ||
            error.HResult == unchecked((int)0x80070005))
            return HardwareReading<T>.AccessDenied(source);

        // COM can report WBEM HRESULTs directly without a ManagementException.
        if (!OperatingSystem.IsWindows()) return HardwareReading<T>.Failed(source, error.Message);
        int code = error is ManagementException management
            ? (int)management.ErrorCode : error.HResult;
        return code switch
        {
            (int)ManagementStatus.AccessDenied => HardwareReading<T>.AccessDenied(source),
            (int)ManagementStatus.NotSupported or (int)ManagementStatus.InvalidClass =>
                HardwareReading<T>.NotAvailable(source, reason: NotAvailableReason.SourceNotSupported),
            _ => HardwareReading<T>.Failed(source, error.Message)
        };
    }
}

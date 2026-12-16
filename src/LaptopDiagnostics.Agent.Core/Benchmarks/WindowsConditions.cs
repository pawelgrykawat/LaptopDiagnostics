using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core.Benchmarks;

[SupportedOSPlatform("windows")]
public static class WindowsConditions
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Size, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, Extended;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Line, Flag, Percent, Saver;
        public uint Seconds, FullSeconds;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint root, out nint scheme);
    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid scheme);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(nint root, nint scheme, nint subgroup, nint setting,
        [Out] byte[]? buffer, ref uint size);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);

    internal static ulong Available()
    {
        var status = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return status.AvailablePhysical;
    }

    public static PowerSnapshot Power()
    {
        var result = GetSystemPowerStatus(out var status)
            ? new PowerSnapshot(status.Line, status.Flag, status.Saver == 1) : new PowerSnapshot();
        result = result with { EffectiveOverlayScheme = PowerOverlay.Read(PowerGetEffectiveOverlayScheme) };
        try
        {
            if (PowerGetActiveScheme(0, out nint ptr) != 0 || ptr == 0) return result;
            try
            {
                result = result with { Scheme = Marshal.PtrToStructure<Guid>(ptr) };
                uint size = 0;
                PowerReadFriendlyName(0, ptr, 0, 0, null, ref size);
                if (size is 0 or > 65536) return result;
                var bytes = new byte[size];
                if (PowerReadFriendlyName(0, ptr, 0, 0, bytes, ref size) == 0)
                    result = result with { PlanName = Encoding.Unicode.GetString(bytes, 0, (int)size).TrimEnd('\0') };
            }
            finally { LocalFree(ptr); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return result;
    }
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace LaptopDiagnostics.Agent.Core;

public interface INvmeSource
{
    byte[] Read(uint disk);
}

[SupportedOSPlatform("windows")]
public sealed class WindowsNvmeSource : INvmeSource
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, [In] byte[] input, int size,
        [Out] byte[] output, int capacity, out int used, IntPtr overlapped);

    // https://learn.microsoft.com/windows/win32/fileio/working-with-nvme-devices
    public byte[] Read(uint disk)
    {
        using var handle = CreateFile($@"\\.\PhysicalDrive{disk}", 0, 3, 0, 3, 0, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());

        const int header = 8, protocol = 40, length = 512;
        const uint ioctlStorageQueryProperty = 0x2d1400;
        // StorageDeviceProtocolSpecificProperty, standard query, NVMe, log page, 02h.
        int[] query = [50, 0, 3, 2, 2, 0, protocol, length, 0, 0, 0, 0];
        var request = new byte[header + protocol + length];
        Buffer.BlockCopy(query, 0, request, 0, header + protocol);
        var response = new byte[request.Length];
        if (!DeviceIoControl(handle, ioctlStorageQueryProperty, request, request.Length, response,
                response.Length, out int used, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());

        uint Field(int index) => BitConverter.ToUInt32(response, index);
        uint offset = Field(24), size = Field(28);
        if (used != response.Length || Field(0) != 48 || Field(4) != 48 || Field(8) != 3 || Field(12) != 2 ||
            offset < protocol || size < length || header + (long)offset + size > used)
            throw new InvalidDataException("Invalid NVMe descriptor.");
        return response[(header + (int)offset)..];
    }
}

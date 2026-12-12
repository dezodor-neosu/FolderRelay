using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FolderRelay;

internal readonly record struct FileVersion(ulong FileId, long Usn)
{
    private const uint ReadFileUsnData = 0x000900eb;

    public static FileVersion? Read(SafeFileHandle file)
    {
        // Request USN_RECORD_V2 on the same read-only handle used to hash the file.
        // A missing journal, unsupported volume or unfamiliar record requires a full read.
        Span<byte> record = stackalloc byte[1024];
        if (!DeviceIoControl(file, ReadFileUsnData, IntPtr.Zero, 0, ref record[0], record.Length,
                out var length, IntPtr.Zero) || length < 60 ||
            BinaryPrimitives.ReadUInt16LittleEndian(record[4..]) != 2)
            return null;

        var id = BinaryPrimitives.ReadUInt64LittleEndian(record[8..]);
        var usn = BinaryPrimitives.ReadInt64LittleEndian(record[24..]);
        return id != 0 && usn > 0 ? new FileVersion(id, usn) : null;
    }

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, int inputSize,
        ref byte output, int outputSize, out int returned, IntPtr overlapped);
}

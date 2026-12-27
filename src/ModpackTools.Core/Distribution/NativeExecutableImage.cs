using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using Microsoft.Win32.SafeHandles;
using ModpackTools.Core.Transactions;

namespace ModpackTools.Core.Distribution;

internal static class NativeExecutableImage
{
    internal const UnixFileMode ExecutableMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
    internal const int ZipExecutableAttributes = (0x8000 | (int)ExecutableMode) << 16;

    internal static void MarkExecutable(SafeFileHandle file)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(file, ExecutableMode);
    }

    internal static void Verify(string path, bool requireExecutableMode)
    {
        WindowsProjectIdentity.GuardAncestors(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!OperatingSystem.IsWindows() && requireExecutableMode)
        {
            const UnixFileMode mask = UnixFileMode.UserExecute | UnixFileMode.SetUser | UnixFileMode.SetGroup;
            if ((File.GetUnixFileMode(input.SafeFileHandle) & mask) != UnixFileMode.UserExecute)
                throw NativePackageManifest.Error("InvalidExecutableMode", "Package executable must be enabled for its owner without set-ID permissions", path);
        }

        bool valid;
        try
        {
            valid = HostPlatform.Rid switch
            {
                "win-x64" => IsWindowsImage(input),
                "linux-x64" => IsLinuxImage(input),
                "osx-arm64" => IsMacImage(input),
                _ => false
            };
        }
        catch (BadImageFormatException)
        {
            valid = false;
        }
        if (!valid)
            throw NativePackageManifest.Error("NotNativeExecutable", $"Package executable must be a native {HostPlatform.Rid} application", path);
    }

    private static bool IsWindowsImage(Stream input)
    {
        using var image = new PEReader(input, PEStreamOptions.LeaveOpen);
        var headers = image.PEHeaders;
        return headers.CoffHeader.Machine == Machine.Amd64 && headers.PEHeader?.Magic == PEMagic.PE32Plus
            && headers.CorHeader is null
            && (headers.CoffHeader.Characteristics & Characteristics.ExecutableImage) != 0
            && (headers.CoffHeader.Characteristics & Characteristics.Dll) == 0;
    }

    private static bool IsLinuxImage(FileStream input)
    {
        Span<byte> header = stackalloc byte[64];
        if (input.Length < header.Length)
            return false;
        input.ReadExactly(header);
        var type = BinaryPrimitives.ReadUInt16LittleEndian(header[16..]);
        // ELF64, little endian, version one; ET_EXEC or PIE for x86-64.
        return header[..7].SequenceEqual("\u007fELF\u0002\u0001\u0001"u8)
            && type is 2 or 3 && BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) == 62
            && BinaryPrimitives.ReadUInt32LittleEndian(header[20..]) == 1
            && BinaryPrimitives.ReadUInt64LittleEndian(header[24..]) != 0
            && BinaryPrimitives.ReadUInt16LittleEndian(header[52..]) == header.Length;
    }

    private static bool IsMacImage(FileStream input)
    {
        Span<byte> header = stackalloc byte[32];
        if (input.Length < header.Length)
            return false;
        input.ReadExactly(header);
        // Little-endian Mach-O64, CPU_TYPE_ARM64, MH_EXECUTE.
        return BinaryPrimitives.ReadUInt32LittleEndian(header) == 0xfeedfacf
            && BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == 0x0100000c
            && BinaryPrimitives.ReadUInt32LittleEndian(header[12..]) == 2
            && BinaryPrimitives.ReadUInt32LittleEndian(header[16..]) > 0
            && BinaryPrimitives.ReadUInt32LittleEndian(header[20..]) <= input.Length - header.Length;
    }
}

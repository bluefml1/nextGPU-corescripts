using System.Text;
using Microsoft.Win32;

namespace NextGPU.Service;

/// <summary>
/// Detects EXEs that Windows will elevate. Uses the embedded manifest
/// requestedExecutionLevel and HKLM AppCompatFlags RUNASADMIN.
/// </summary>
internal static class PeManifest
{
    private const int RtManifest = 24;

    public static bool RequiresAdministrator(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;

        if (HasRunAsAdminCompat(path))
            return true;

        string? manifest = TryReadManifest(path);
        if (string.IsNullOrWhiteSpace(manifest))
            return false;

        return manifest.Contains("requireAdministrator", StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasRunAsAdminCompat(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers");
            if (key == null)
                return false;

            object? raw = key.GetValue(full) ?? key.GetValue(path);
            string? flags = raw as string;
            return !string.IsNullOrWhiteSpace(flags) &&
                   flags.Contains("RUNASADMIN", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static string? TryReadManifest(string path)
    {
        try
        {
            byte[] data = File.ReadAllBytes(path);
            if (data.Length < 64 || data[0] != (byte)'M' || data[1] != (byte)'Z')
                return null;

            int pe = BitConverter.ToInt32(data, 0x3C);
            if (pe <= 0 || pe + 24 >= data.Length)
                return null;
            if (data[pe] != (byte)'P' || data[pe + 1] != (byte)'E')
                return null;

            int coff = pe + 4;
            ushort sections = BitConverter.ToUInt16(data, coff + 2);
            ushort optSize = BitConverter.ToUInt16(data, coff + 16);
            int opt = coff + 20;
            if (opt + optSize > data.Length || optSize < 2)
                return null;

            ushort magic = BitConverter.ToUInt16(data, opt);
            int ddOffset = magic == 0x20B ? 112 : magic == 0x10B ? 96 : -1;
            if (ddOffset < 0 || opt + ddOffset + 24 > data.Length)
                return null;

            uint resourceRva = BitConverter.ToUInt32(data, opt + ddOffset + 16);
            uint resourceSize = BitConverter.ToUInt32(data, opt + ddOffset + 20);
            if (resourceRva == 0 || resourceSize == 0)
                return FallbackManifestSearch(data);

            int sectionTable = opt + optSize;
            if (!TryRvaToOffset(data, sectionTable, sections, resourceRva, out int resourceOff))
                return FallbackManifestSearch(data);

            if (!TryFindManifest(data, resourceOff, resourceOff, out uint manifestRva, out uint manifestSize))
                return FallbackManifestSearch(data);

            if (!TryRvaToOffset(data, sectionTable, sections, manifestRva, out int manifestOff))
                return FallbackManifestSearch(data);
            if (manifestOff < 0 || manifestSize == 0 || manifestOff + manifestSize > data.Length)
                return FallbackManifestSearch(data);

            return DecodeManifest(data, manifestOff, (int)manifestSize);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryFindManifest(
        byte[] data,
        int resourceBase,
        int dirOff,
        out uint rva,
        out uint size)
    {
        rva = 0;
        size = 0;
        if (!TryReadDir(data, dirOff, out ushort named, out ushort ids))
            return false;

        int entries = named + ids;
        int entryOff = dirOff + 16;
        for (int i = 0; i < entries; i++)
        {
            int e = entryOff + i * 8;
            if (e + 8 > data.Length)
                return false;
            uint name = BitConverter.ToUInt32(data, e);
            uint offset = BitConverter.ToUInt32(data, e + 4);
            bool isDir = (offset & 0x80000000) != 0;
            int child = resourceBase + (int)(offset & 0x7FFFFFFF);
            bool typeMatch = (name & 0x80000000) == 0 && name == RtManifest;
            if (!typeMatch)
                continue;
            if (!isDir)
                return false;
            return TryFindFirstLeaf(data, resourceBase, child, out rva, out size);
        }

        return false;
    }

    private static bool TryFindFirstLeaf(
        byte[] data,
        int resourceBase,
        int dirOff,
        out uint rva,
        out uint size)
    {
        rva = 0;
        size = 0;
        if (!TryReadDir(data, dirOff, out ushort named, out ushort ids))
            return false;

        int entries = named + ids;
        int entryOff = dirOff + 16;
        for (int i = 0; i < entries; i++)
        {
            int e = entryOff + i * 8;
            if (e + 8 > data.Length)
                return false;
            uint offset = BitConverter.ToUInt32(data, e + 4);
            bool isDir = (offset & 0x80000000) != 0;
            int child = resourceBase + (int)(offset & 0x7FFFFFFF);
            if (isDir)
            {
                if (TryFindFirstLeaf(data, resourceBase, child, out rva, out size))
                    return true;
                continue;
            }

            if (child + 16 > data.Length)
                return false;
            rva = BitConverter.ToUInt32(data, child);
            size = BitConverter.ToUInt32(data, child + 4);
            return rva != 0 && size != 0;
        }

        return false;
    }

    private static bool TryReadDir(byte[] data, int off, out ushort named, out ushort ids)
    {
        named = 0;
        ids = 0;
        if (off < 0 || off + 16 > data.Length)
            return false;
        named = BitConverter.ToUInt16(data, off + 12);
        ids = BitConverter.ToUInt16(data, off + 14);
        return true;
    }

    private static bool TryRvaToOffset(
        byte[] data,
        int sectionTable,
        ushort sections,
        uint rva,
        out int offset)
    {
        offset = 0;
        for (int i = 0; i < sections; i++)
        {
            int s = sectionTable + i * 40;
            if (s + 40 > data.Length)
                return false;
            uint virtSize = BitConverter.ToUInt32(data, s + 8);
            uint virtAddr = BitConverter.ToUInt32(data, s + 12);
            uint rawSize = BitConverter.ToUInt32(data, s + 16);
            uint rawPtr = BitConverter.ToUInt32(data, s + 20);
            uint span = Math.Max(virtSize, rawSize);
            if (rva >= virtAddr && rva < virtAddr + span)
            {
                offset = (int)(rawPtr + (rva - virtAddr));
                return offset >= 0 && offset < data.Length;
            }
        }

        return false;
    }

    private static string DecodeManifest(byte[] data, int offset, int size)
    {
        if (size >= 2 && data[offset] == 0xFF && data[offset + 1] == 0xFE)
            return Encoding.Unicode.GetString(data, offset, size);
        if (size >= 2 && data[offset] == 0xFE && data[offset + 1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(data, offset, size);
        return Encoding.UTF8.GetString(data, offset, size);
    }

    private static string? FallbackManifestSearch(byte[] data)
    {
        string utf8 = Encoding.UTF8.GetString(data);
        if (utf8.Contains("requestedExecutionLevel", StringComparison.OrdinalIgnoreCase))
            return utf8;
        string utf16 = Encoding.Unicode.GetString(data);
        if (utf16.Contains("requestedExecutionLevel", StringComparison.OrdinalIgnoreCase))
            return utf16;
        return null;
    }
}

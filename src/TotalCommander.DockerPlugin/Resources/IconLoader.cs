using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace TotalCommander.DockerPlugin.Resources;

public static class IconLoader
{
    private const string ContainerActiveResource = "TotalCommander.DockerPlugin.Resources.container_active.ico";
    private const string ContainerInactiveResource = "TotalCommander.DockerPlugin.Resources.container_inactive.ico";
    private const string VolumeActiveResource = "TotalCommander.DockerPlugin.Resources.volume_active.ico";
    private const string VolumeInactiveResource = "TotalCommander.DockerPlugin.Resources.volume_inactive.ico";

    private static readonly ConcurrentDictionary<(string Resource, int Size), IntPtr> s_cache = new();

    public static IntPtr GetContainerIcon(bool active, bool small)
        => GetIcon(active ? ContainerActiveResource : ContainerInactiveResource, small ? 16 : 32);

    public static IntPtr GetVolumeIcon(bool active, bool small)
        => GetIcon(active ? VolumeActiveResource : VolumeInactiveResource, small ? 16 : 32);

    public static IntPtr GetContainersFolderIcon(bool small)
        => GetIcon("TotalCommander.DockerPlugin.Resources.folder_containers.ico", small ? 16 : 32);

    public static IntPtr GetVolumesFolderIcon(bool small)
        => GetIcon("TotalCommander.DockerPlugin.Resources.folder_volumes.ico", small ? 16 : 32);

    public static IntPtr GetJournalIcon(bool small)
        => GetIcon("TotalCommander.DockerPlugin.Resources.journal.ico", small ? 16 : 32);

    private static IntPtr GetIcon(string resourceName, int size)
    {
        if (!OperatingSystem.IsWindows())
            return IntPtr.Zero;

        return s_cache.GetOrAdd((resourceName, size), static key => LoadIcon(key.Resource, key.Size));
    }

    private static IntPtr LoadIcon(string resourceName, int targetSize)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            if (stream is null)
                return IntPtr.Zero;

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            var icoBytes = ms.ToArray();

            var imageBytes = ExtractEntryBytes(icoBytes, targetSize);
            if (imageBytes is null || imageBytes.Length == 0)
                return IntPtr.Zero;

            return CreateIconFromResourceEx(imageBytes, (uint)imageBytes.Length, true, 0x00030000, targetSize, targetSize, 0);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private static byte[]? ExtractEntryBytes(byte[] ico, int targetSize)
    {
        if (ico.Length < 6)
            return null;

        var count = BitConverter.ToUInt16(ico, 4);
        if (count == 0 || ico.Length < 6 + count * 16)
            return null;

        int chosenOffset = -1;
        int chosenLength = -1;

        for (var i = 0; i < count; i++)
        {
            var entryPos = 6 + i * 16;
            int width = ico[entryPos] == 0 ? 256 : ico[entryPos];
            var length = (int)BitConverter.ToUInt32(ico, entryPos + 8);
            var offset = (int)BitConverter.ToUInt32(ico, entryPos + 12);

            if (offset < 0 || length <= 0 || offset + length > ico.Length)
                continue;

            if (chosenOffset < 0 || width == targetSize)
            {
                chosenOffset = offset;
                chosenLength = length;
                if (width == targetSize)
                    break;
            }
        }

        if (chosenOffset < 0)
            return null;

        var result = new byte[chosenLength];
        Buffer.BlockCopy(ico, chosenOffset, result, 0, chosenLength);
        return result;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(
        byte[] pbIconBits,
        uint cbIconBits,
        bool fIcon,
        uint dwVersion,
        int cxDesired,
        int cyDesired,
        uint uFlags);
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TotalCommander.DockerPlugin.Commander.Docker;
using TotalCommander.DockerPlugin.Resources;
using TotalCommander.DockerPlugin.Volumes;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using TotalCommander.Plugin.FileSystem.Models;
using TotalCommander.Plugin.FileSystem.Native.Bridge.Models;
using Path = TotalCommander.DockerPlugin.Infrastructure.Path.Path;
using ModelDirectory = TotalCommander.Plugin.FileSystem.Models.Directory;

namespace TotalCommander.DockerPlugin.Plugin;

// One saved SSH connection, the same layout as the local node, but volumes are reached through
// file endpoints on the remote host instead of Windows paths:
//   \                      -> folders "containers" and "volumes"
//   \containers\...        -> containers through the remote docker CLI
//   \volumes\<name>\...    -> volume files through endpoints (Linux mountpoint based)
// Paths are relative to the node (no node segment).
public sealed class RemoteNodePlugin(
    IDockerExecutor dockerExecutor,
    IVolumeCatalog volumeCatalog,
    Func<VolumeLocation, IFileEndpoint> endpointFor,
    Func<string, IFileEndpoint> containerFor)
{
    private const string ContainersArea = "containers";
    private const string VolumesArea = "volumes";
    private const char Separator = '\\';
    private const string Root = "\\";

    private sealed record VolumeTarget(IFileEndpoint Endpoint, string Absolute, VolumeLocation Location);

    private readonly object _volumeLock = new();

    private Dictionary<string, VolumeLocation>? _volumeCache;

    public IEnumerable<Entry> EnumerateEntries(string path)
    {
        var (area, rest) = SplitArea(path);

        if (area is null)
            return [new ModelDirectory(ContainersArea), new ModelDirectory(VolumesArea)];

        if (IsArea(area, ContainersArea))
            return EnumerateContainers(rest);

        if (IsArea(area, VolumesArea))
            return EnumerateVolumes(path, rest);

        return [];
    }

    public IntPtr ExtractIcon(string path, bool small)
    {
        var (area, rest) = SplitArea(path);
        var depth = Depth(rest);

        if (area is null)
            return IconLoader.GetContainerIcon(active: true, small);

        if (IsArea(area, ContainersArea))
        {
            return depth switch
            {
                0 => IconLoader.GetContainersFolderIcon(small),
                1 => IconLoader.GetContainerIcon(active: true, small),
                _ => IntPtr.Zero,
            };
        }

        if (IsArea(area, VolumesArea))
        {
            if (depth == 0)
                return IconLoader.GetVolumesFolderIcon(small);

            if (depth == 1 && TryGetVolume(VolumePath.Parse(rest).VolumeName!, out var volume))
                return IconLoader.GetVolumeIcon(volume.IsActive, small);
        }

        return IntPtr.Zero;
    }

    public void CreateFile(string path)
    {
        if (IsVolumePath(path))
        {
            if (ResolveVolume(path, allowVolumeRoot: false) is { } target)
                target.Endpoint.WriteAll(target.Absolute, new MemoryStream(), overwrite: false);
            return;
        }

        dockerExecutor.CreateFile(ContainerPath(path));
    }

    public void DeleteFile(string path)
    {
        if (IsVolumePath(path))
        {
            if (ResolveVolume(path, allowVolumeRoot: false) is { } target)
                target.Endpoint.DeleteFile(target.Absolute);
            return;
        }

        dockerExecutor.DeleteFile(ContainerPath(path));
    }

    public void DeleteDirectory(string path)
    {
        if (IsVolumePath(path))
        {
            if (ResolveVolume(path, allowVolumeRoot: false) is { } target)
                target.Endpoint.DeleteDirectory(target.Absolute);
            return;
        }

        dockerExecutor.DeleteDirectory(ContainerPath(path));
    }

    public void CreateDirectory(string path)
    {
        if (IsVolumePath(path))
        {
            if (ResolveVolume(path, allowVolumeRoot: false) is { } target)
                target.Endpoint.CreateDirectory(target.Absolute);
            return;
        }

        dockerExecutor.CreateDirectory(ContainerPath(path));
    }

    public ExecuteResult Execute(string path, string command)
    {
        if (IsVolumePath(path))
            return ExecuteResult.Error;

        return dockerExecutor.Execute(ContainerPath(path), command);
    }

    public CopyResult Rename(string source, string destination, bool overwrite)
    {
        if (IsArea(SplitArea(source).Area, ContainersArea) && IsArea(SplitArea(destination).Area, ContainersArea))
            return dockerExecutor.Rename(ContainerPath(source), ContainerPath(destination), overwrite);

        if (!IsVolumePath(source) || !IsVolumePath(destination))
            return CopyResult.Error;

        var from = ResolveVolume(source, allowVolumeRoot: false);
        var to = ResolveVolume(destination, allowVolumeRoot: false);
        if (from is null || to is null || from.Location.Name != to.Location.Name)
            return CopyResult.Error;

        return from.Endpoint.Rename(from.Absolute, to.Absolute, overwrite);
    }

    // Copy and Move with a file endpoint on one side. Containers and volumes are both supported here.
    // Volumes are never removed by a move (see VolumeCopier), so the source is only resolved for reading.
    internal FileSide? ResolveFileSide(string path, bool forWrite)
    {
        var (area, rest) = SplitArea(path);

        if (IsArea(area, VolumesArea))
        {
            var target = ResolveVolume(path, allowVolumeRoot: !forWrite);
            return target is null ? null : new FileSide(target.Endpoint, target.Absolute, IsVolume: true);
        }

        if (IsArea(area, ContainersArea))
        {
            var parsed = Path.Parse(rest);
            if (parsed.Container is null || parsed.LocalPath is null)
                return null;

            return new FileSide(containerFor(parsed.Container.Name), parsed.LocalPath, IsVolume: false);
        }

        return null;
    }

    // Opens a remote file: it is downloaded to the temp folder first, then handed to the shell.
    public void Open(string path)
    {
        var side = ResolveFileSide(path, forWrite: false);
        if (side is null)
            return;

        var localPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetFileName(path));
        using (var source = side.Endpoint.OpenRead(side.Absolute))
        using (var file = System.IO.File.Create(localPath))
        {
            source.CopyTo(file);
        }

        Process.Start(new ProcessStartInfo(localPath) { UseShellExecute = true });
    }
    private IEnumerable<Entry> EnumerateContainers(string rest)
    {
        var parsed = Path.Parse(rest);

        return parsed.Container is null
            ? dockerExecutor.EnumerateContainers().Cast<Entry>()
            : dockerExecutor.EnumerateContainer(parsed);
    }

    private IEnumerable<Entry> EnumerateVolumes(string path, string rest)
    {
        if (rest == Root)
            return RefreshVolumeCache().Values.Select(v => (Entry)new ModelDirectory(v.DisplayName));

        var target = ResolveVolume(path, allowVolumeRoot: true);
        return target is null ? [] : target.Endpoint.List(target.Absolute);
    }

    private Dictionary<string, VolumeLocation> RefreshVolumeCache()
    {
        var map = new Dictionary<string, VolumeLocation>(StringComparer.Ordinal);
        foreach (var volume in volumeCatalog.List())
            map[volume.DisplayName] = volume;

        lock (_volumeLock)
        {
            _volumeCache = map;
        }

        return map;
    }

    private bool TryGetVolume(string displayName, out VolumeLocation location)
    {
        Dictionary<string, VolumeLocation>? cache;
        lock (_volumeLock)
        {
            cache = _volumeCache;
        }

        cache ??= RefreshVolumeCache();

        return cache.TryGetValue(displayName, out location!);
    }

    private VolumeTarget? ResolveVolume(string path, bool allowVolumeRoot)
    {
        var parsed = VolumePath.Parse(SplitArea(path).Remainder);
        if (parsed.VolumeName is null)
            return null;

        if (!allowVolumeRoot && string.IsNullOrEmpty(parsed.RelativePath))
            return null;

        if (!TryGetVolume(parsed.VolumeName, out var location) || location.LinuxMountpoint is null)
            return null;

        var absolute = string.IsNullOrEmpty(parsed.RelativePath)
            ? location.LinuxMountpoint
            : location.LinuxMountpoint.TrimEnd('/') + "/" + parsed.RelativePath.Replace(Separator, '/');

        return new VolumeTarget(endpointFor(location), absolute, location);
    }

    private static (string? Area, string Remainder) SplitArea(string path)
    {
        var parts = path.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return (null, Root);

        var rest = parts.Length > 1
            ? Separator.ToString() + string.Join(Separator, parts.Skip(1))
            : Root;

        return (parts[0], rest);
    }

    private static bool IsArea(string? area, string expected) =>
        string.Equals(area, expected, StringComparison.OrdinalIgnoreCase);

    private static int Depth(string rest) =>
        rest == Root ? 0 : rest.Split(Separator, StringSplitOptions.RemoveEmptyEntries).Length;

    private static Path ContainerPath(string path)
    {
        var (area, rest) = SplitArea(path);

        return IsArea(area, ContainersArea) ? Path.Parse(rest) : Path.Parse(Root);
    }

    private static bool IsVolumePath(string path) => IsArea(SplitArea(path).Area, VolumesArea);
}

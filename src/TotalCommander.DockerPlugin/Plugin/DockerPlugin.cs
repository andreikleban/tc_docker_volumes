using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TotalCommander.DockerPlugin.Commander.Docker;
using TotalCommander.DockerPlugin.Resources;
using TotalCommander.DockerPlugin.Volumes;
using TotalCommander.Plugin.FileSystem.Interface;
using TotalCommander.Plugin.FileSystem.Interface.Extensions;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using TotalCommander.Plugin.FileSystem.Models;
using TotalCommander.Plugin.FileSystem.Native.Bridge.Models;
using Path = TotalCommander.DockerPlugin.Infrastructure.Path.Path;
using ModelDirectory = TotalCommander.Plugin.FileSystem.Models.Directory;

namespace TotalCommander.DockerPlugin.Plugin;

public sealed class DockerPlugin : IFileSystemPlugin, IFileHub, IDirectoryHub, IExecutionHub, IMoveHub, IIconHub
{
    private readonly IDockerExecutor _dockerExecutor;

    private readonly IVolumeCatalog _volumeCatalog;

    private readonly VolumeFileSystem _volumes;

    private readonly object _volumeLock = new();

    private Dictionary<string, VolumeLocation>? _volumeCache;

    public DockerPlugin()
        : this(new DockerExecutor(), new DockerVolumeCatalog(), new VolumeFileSystem())
    {
    }

    public DockerPlugin(IDockerExecutor dockerExecutor, IVolumeCatalog volumeCatalog, VolumeFileSystem volumes)
    {
        _dockerExecutor = dockerExecutor;
        _volumeCatalog = volumeCatalog;
        _volumes = volumes;
    }

    public string Name => "docker";

    public IEnumerable<Entry> EnumerateEntries(string path)
    {
        var parsed = Path.Parse(path);

        if (parsed.Container is null)
            return EnumerateRoot();

        if (TryGetVolume(parsed.Container.Name, out _))
        {
            var absolute = ResolveVolume(path);
            return absolute is null ? [] : _volumes.Enumerate(absolute);
        }

        return _dockerExecutor.EnumerateContainer(parsed);
    }

    public void Init()
    {
#if DEBUG
        Trace.AutoFlush = true;
        Trace.Listeners.Add(new TextWriterTraceListener("docker.log"));
#endif
    }

    public IntPtr ExtractIcon(string remoteName, bool small)
    {
        var parsed = VolumePath.Parse(remoteName);
        if (parsed.VolumeName is null or ".." || !string.IsNullOrEmpty(parsed.RelativePath))
            return IntPtr.Zero;

        return TryGetVolume(parsed.VolumeName, out var volume)
            ? IconLoader.GetVolumeIcon(volume.IsActive, small)
            : IconLoader.GetContainerIcon(active: true, small);
    }

    void IFileHub.Create(string path)
    {
        if (IsVolumePath(path))
        {
            var absolute = ResolveMutable(path);
            if (absolute is not null)
                _volumes.CreateFile(absolute);
            return;
        }

        _dockerExecutor.CreateFile(Path.Parse(path));
    }

    void IFileHub.Delete(string path)
    {
        if (IsVolumePath(path))
        {
            var absolute = ResolveMutable(path);
            if (absolute is not null)
                _volumes.DeleteFile(absolute);
            return;
        }

        _dockerExecutor.DeleteFile(Path.Parse(path));
    }

    void IDirectoryHub.Delete(string path)
    {
        if (IsVolumePath(path))
        {
            var absolute = ResolveMutable(path);
            if (absolute is not null)
                _volumes.DeleteDirectory(absolute);
            return;
        }

        _dockerExecutor.DeleteDirectory(Path.Parse(path));
    }

    void IDirectoryHub.Create(string path)
    {
        if (IsVolumePath(path))
        {
            var absolute = ResolveMutable(path);
            if (absolute is not null)
                _volumes.CreateDirectory(absolute);
            return;
        }

        _dockerExecutor.CreateDirectory(Path.Parse(path));
    }

    public ExecuteResult Execute(string path, string command)
    {
        if (IsVolumePath(path))
            return ExecuteResult.Error;

        return _dockerExecutor.Execute(Path.Parse(path), command);
    }

    void IFileHub.Open(string path)
    {
        if (IsVolumePath(path))
        {
            var absolute = ResolveVolume(path);
            if (absolute is not null && System.IO.File.Exists(absolute))
                OpenFile(absolute);
            return;
        }

        var localPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetFileName(path));

        var source = Path.Parse(path);
        var destination = new Path(Container: null, LocalPath: localPath);

        var copyResult = _dockerExecutor.Copy(source, destination, overwrite: true, Direction.Out);
        if (copyResult is CopyResult.Error)
            return;

        Process.Start(new ProcessStartInfo(localPath) { UseShellExecute = true });
    }

    public CopyResult Copy(string source, string destination, bool overwrite, Direction direction)
    {
        if (IsVolumeTransfer(source, destination, direction))
            return VolumeTransfer(source, destination, direction, (s, d) => _volumes.Copy(s, d, overwrite));

        var sourcePath = direction switch
        {
            Direction.In => new Path(Container: null, LocalPath: source),
            Direction.Out or Direction.Inter => Path.Parse(source),
            _ => null,
        };

        var destinationPath = direction switch
        {
            Direction.In or Direction.Inter => Path.Parse(destination),
            Direction.Out => new Path(Container: null, LocalPath: destination),
            _ => null,
        };

        if (sourcePath is null || destinationPath is null)
            return CopyResult.Error;

        return _dockerExecutor.Copy(sourcePath, destinationPath, overwrite, direction);
    }

    public CopyResult Move(string source, string destination, bool overwrite, Direction direction)
    {
        if (IsVolumeTransfer(source, destination, direction))
        {
            // Moving out of a volume only copies: the volume source is never removed (see Delete).
            // Moving into a volume removes the local source only after a successful copy.
            return IsVolumePath(source)
                ? VolumeTransfer(source, destination, direction, (s, d) => _volumes.Copy(s, d, overwrite))
                : VolumeTransfer(source, destination, direction, (s, d) => _volumes.Move(s, d, overwrite));
        }

        var sourcePath = direction switch
        {
            Direction.In => new Path(Container: null, LocalPath: source),
            Direction.Out or Direction.Inter => Path.Parse(source),
            _ => null,
        };

        var destinationPath = direction switch
        {
            Direction.In or Direction.Inter => Path.Parse(destination),
            Direction.Out => new Path(Container: null, LocalPath: destination),
            _ => null,
        };

        if (sourcePath is null || destinationPath is null)
            return CopyResult.Error;

        return _dockerExecutor.Move(sourcePath, destinationPath, overwrite, direction);
    }

    public CopyResult Rename(string source, string destination, bool overwrite)
    {
        if (IsVolumePath(source) || IsVolumePath(destination))
        {
            var absoluteSource = ResolveMutable(source);
            var absoluteDestination = ResolveMutable(destination);
            if (absoluteSource is null || absoluteDestination is null)
                return CopyResult.Error;

            return _volumes.Rename(absoluteSource, absoluteDestination, overwrite);
        }

        return _dockerExecutor.Rename(Path.Parse(source), Path.Parse(destination), overwrite);
    }

    private IEnumerable<Entry> EnumerateRoot()
    {
        var containers = _dockerExecutor.EnumerateContainers().ToList();
        var containerNames = new HashSet<string>(containers.Select(c => c.Name), StringComparer.Ordinal);

        var volumes = RefreshVolumeCache(containerNames);

        return containers
            .Cast<Entry>()
            .Concat(volumes.Values.Select(v => (Entry)new ModelDirectory(v.DisplayName)));
    }

    private Dictionary<string, VolumeLocation> RefreshVolumeCache(HashSet<string>? containerNames = null)
    {
        var map = new Dictionary<string, VolumeLocation>(StringComparer.Ordinal);
        foreach (var volume in _volumeCatalog.List())
        {
            if (containerNames is not null && containerNames.Contains(volume.DisplayName))
                continue;

            map[volume.DisplayName] = volume;
        }

        lock (_volumeLock)
        {
            _volumeCache = map;
        }

        return map;
    }

    private bool TryGetVolume(string name, out VolumeLocation location)
    {
        Dictionary<string, VolumeLocation>? cache;
        lock (_volumeLock)
        {
            cache = _volumeCache;
        }

        cache ??= RefreshVolumeCache();

        return cache.TryGetValue(name, out location!);
    }

    private bool IsVolumePath(string path)
    {
        var parsed = VolumePath.Parse(path);
        return parsed.VolumeName is not null && TryGetVolume(parsed.VolumeName, out _);
    }

    // Files without an association (PG_VERSION, CURRENT, ...) make ShellExecute throw;
    // an unhandled exception here would take Total Commander down. Fall back to the "Open with" dialog.
    private static void OpenFile(string absolutePath)
    {
        try
        {
            Process.Start(new ProcessStartInfo(absolutePath) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Process.Start(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL \"{absolutePath}\"") { UseShellExecute = false });
        }
    }

    private bool IsVolumeTransfer(string source, string destination, Direction direction) => direction switch
    {
        Direction.In => IsVolumePath(destination),
        Direction.Out => IsVolumePath(source),
        Direction.Inter => IsVolumePath(source) || IsVolumePath(destination),
        _ => false,
    };

    private CopyResult VolumeTransfer(string source, string destination, Direction direction, Func<string, string, CopyResult> operation)
    {
        // Container <-> volume transfer is out of scope.
        if (direction is Direction.Inter && IsVolumePath(source) != IsVolumePath(destination))
            return CopyResult.Error;

        var absoluteSource = IsVolumePath(source) ? ResolveMutable(source) : source;
        var absoluteDestination = IsVolumePath(destination) ? ResolveMutable(destination) : destination;

        if (absoluteSource is null || absoluteDestination is null)
            return CopyResult.Error;

        return operation(absoluteSource, absoluteDestination);
    }

    // Resolves any path under a volume, including the volume root itself.
    private string? ResolveVolume(string path)
    {
        var volumePath = VolumePath.Parse(path);
        if (volumePath.VolumeName is null || !TryGetVolume(volumePath.VolumeName, out var location))
            return null;

        return string.IsNullOrEmpty(volumePath.RelativePath)
            ? location.WindowsPath
            : System.IO.Path.Combine(location.WindowsPath, volumePath.RelativePath);
    }

    // Mutating operations never touch the volume root: volume management is out of scope.
    private string? ResolveMutable(string path)
    {
        var parsed = VolumePath.Parse(path);
        if (parsed.VolumeName is null || string.IsNullOrEmpty(parsed.RelativePath))
            return null;

        return ResolveVolume(path);
    }
}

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

// Plugin layout:
//   \                      -> folders "containers" and "volumes"
//   \containers\           -> running containers
//   \containers\<name>\    -> "Файлы" (container filesystem) and "Журнал" (docker logs), see ContainerLayout
//   \containers\<name>\Файлы\... -> container filesystem
//   \volumes\              -> volumes (name plus active container in parentheses)
//   \volumes\<name>\...    -> volume filesystem
public sealed class DockerPlugin : IFileSystemPlugin, IFileHub, IDirectoryHub, IExecutionHub, IMoveHub, IIconHub
{
    private const string ContainersArea = "containers";
    private const string VolumesArea = "volumes";
    private const char Separator = '\\';
    private const string Root = "\\";

    private readonly IDockerExecutor _dockerExecutor;

    private readonly IVolumeCatalog _volumeCatalog;

    private readonly VolumeFileSystem _volumes;

    private readonly IJournalConsole _journal;

    private readonly object _volumeLock = new();

    private Dictionary<string, VolumeLocation>? _volumeCache;

    public DockerPlugin()
        : this(new DockerExecutor(), new DockerVolumeCatalog(), new VolumeFileSystem())
    {
    }

    public DockerPlugin(IDockerExecutor dockerExecutor, IVolumeCatalog volumeCatalog, VolumeFileSystem volumes, IJournalConsole? journal = null)
    {
        _dockerExecutor = dockerExecutor;
        _volumeCatalog = volumeCatalog;
        _volumes = volumes;
        _journal = journal ?? new LocalJournalConsole();
    }

    public string Name => "docker";

    public IEnumerable<Entry> EnumerateEntries(string path)
    {
        var (area, rest) = SplitArea(path);

        if (area is null)
            return RootFolders();

        if (IsArea(area, ContainersArea))
            return EnumerateContainers(rest);

        if (IsArea(area, VolumesArea))
            return EnumerateVolumes(path, rest);

        return [];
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
        var (area, rest) = SplitArea(remoteName);
        var depth = Depth(rest);

        if (area is null)
            return IconLoader.GetContainerIcon(active: true, small);

        if (IsArea(area, ContainersArea))
        {
            if (depth == 2 && ContainerLayout.IsJournal(rest, out _))
                return IconLoader.GetJournalIcon(small);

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

    void IFileHub.Create(string path)
    {
        if (IsVolumePath(path))
        {
            var absolute = ResolveMutable(path);
            if (absolute is not null)
                _volumes.CreateFile(absolute);
            return;
        }

        if (ContainerFilesPath(path) is { } file)
            _dockerExecutor.CreateFile(file);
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

        if (ContainerFilesPath(path) is { } file)
            _dockerExecutor.DeleteFile(file);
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

        if (ContainerFilesPath(path) is { } directory)
            _dockerExecutor.DeleteDirectory(directory);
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

        if (ContainerFilesPath(path) is { } directory)
            _dockerExecutor.CreateDirectory(directory);
    }

    public ExecuteResult Execute(string path, string command)
    {
        if (IsVolumePath(path))
            return ExecuteResult.Error;

        return ContainerFilesPath(path) is { } files
            ? _dockerExecutor.Execute(files, command)
            : ExecuteResult.Error;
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

        var (area, rest) = SplitArea(path);
        if (IsArea(area, ContainersArea) && ContainerLayout.IsJournal(rest, out var container))
        {
            _journal.Open(container);
            return;
        }

        var source = ContainerFilesPath(path);
        if (source is null)
            return;

        var localPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetFileName(path));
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
            Direction.Out or Direction.Inter => ContainerFilesPath(source),
            _ => null,
        };

        var destinationPath = direction switch
        {
            Direction.In or Direction.Inter => ContainerFilesPath(destination),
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
            // Moving out of a volume only copies: the volume source is never removed by the plugin.
            // Moving into a volume removes the local source only after a successful copy.
            return IsVolumePath(source)
                ? VolumeTransfer(source, destination, direction, (s, d) => _volumes.Copy(s, d, overwrite))
                : VolumeTransfer(source, destination, direction, (s, d) => _volumes.Move(s, d, overwrite));
        }

        var sourcePath = direction switch
        {
            Direction.In => new Path(Container: null, LocalPath: source),
            Direction.Out or Direction.Inter => ContainerFilesPath(source),
            _ => null,
        };

        var destinationPath = direction switch
        {
            Direction.In or Direction.Inter => ContainerFilesPath(destination),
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

        if (ContainerFilesPath(source) is not { } containerFrom || ContainerFilesPath(destination) is not { } containerTo)
            return CopyResult.Error;

        return _dockerExecutor.Rename(containerFrom, containerTo, overwrite);
    }

    // Volume side of a copy between nodes. Local containers are not resolved here: they keep the local executor.
    internal FileSide? ResolveFileSide(string path, bool forWrite)
    {
        if (!IsVolumePath(path))
            return null;

        var absolute = forWrite ? ResolveMutable(path) : ResolveVolume(path);
        return absolute is null ? null : new FileSide(new LocalVolumeEndpoint(_volumes), absolute, IsVolume: true);
    }
    private static IEnumerable<Entry> RootFolders() =>
    [
        new ModelDirectory(ContainersArea),
        new ModelDirectory(VolumesArea),
    ];

    private IEnumerable<Entry> EnumerateContainers(string rest)
    {
        if (rest == Root)
            return _dockerExecutor.EnumerateContainers().Cast<Entry>();

        if (ContainerLayout.IsContainerRoot(rest))
            return ContainerLayout.RootEntries();

        var files = ContainerLayout.FilesRest(rest);
        return files is null
            ? []
            : _dockerExecutor.EnumerateContainer(Path.Parse(files));
    }

    private IEnumerable<Entry> EnumerateVolumes(string path, string rest)
    {
        if (rest == Root)
            return RefreshVolumeCache().Values.Select(v => (Entry)new ModelDirectory(v.DisplayName));

        var absolute = ResolveVolume(path);
        return absolute is null ? [] : _volumes.Enumerate(absolute);
    }

    private Dictionary<string, VolumeLocation> RefreshVolumeCache()
    {
        var map = new Dictionary<string, VolumeLocation>(StringComparer.Ordinal);
        foreach (var volume in _volumeCatalog.List())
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

    // Container filesystem path under "Файлы". Container root and "Журнал" have no filesystem: null.
    private static Path? ContainerFilesPath(string path)
    {
        var (area, rest) = SplitArea(path);
        if (!IsArea(area, ContainersArea))
            return null;

        var files = ContainerLayout.FilesRest(rest);
        return files is null ? null : Path.Parse(files);
    }

    private bool IsVolumePath(string path) => IsArea(SplitArea(path).Area, VolumesArea);

    // Resolves any path under a volume, including the volume root itself.
    private string? ResolveVolume(string path)
    {
        if (!IsVolumePath(path))
            return null;

        var volumePath = VolumePath.Parse(SplitArea(path).Remainder);
        if (volumePath.VolumeName is null || !TryGetVolume(volumePath.VolumeName, out var location))
            return null;

        return string.IsNullOrEmpty(volumePath.RelativePath)
            ? location.WindowsPath
            : System.IO.Path.Combine(location.WindowsPath, volumePath.RelativePath);
    }

    // Mutating operations never touch the volume root: volume management is out of scope.
    private string? ResolveMutable(string path)
    {
        var parsed = VolumePath.Parse(SplitArea(path).Remainder);
        if (parsed.VolumeName is null || string.IsNullOrEmpty(parsed.RelativePath))
            return null;

        return ResolveVolume(path);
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
}

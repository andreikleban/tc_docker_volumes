using System;
using System.Collections.Generic;
using System.Linq;
using TotalCommander.Plugin.Shared.Infrastructure.Logger;
using TotalCommander.DockerPlugin.Docker;

namespace TotalCommander.DockerPlugin.Volumes;

public sealed class DockerVolumeCatalog : IVolumeCatalog
{
    private readonly IDockerCli _cli;

    public DockerVolumeCatalog()
        : this(new LocalDockerCli())
    {
    }

    // remoteDockerRoot is the Docker root directory of a remote host (from `docker info`). Null means local.
    public DockerVolumeCatalog(IDockerCli cli, string? remoteDockerRoot = null)
    {
        _cli = cli;
        _remoteDockerRoot = remoteDockerRoot;
    }

    private readonly string? _remoteDockerRoot;

    private readonly ILogger _logger = new TraceLogger("volumes.log");

    public IEnumerable<VolumeLocation> List()
    {
        // One call: names and mountpoints together. Passing names back to `inspect` would hit the
        // command-line length limit with many volumes and would race with volumes removed in between.
        string[] commands =
        [
            "volume",
            "ls",
            "--format",
            "{{.Name}}|{{.Mountpoint}}"
        ];

        var output = _cli.Run(commands);
        var activeVolumes = GetActiveVolumeContainers();

        return DockerVolumeCatalogParser.Parse(output, _logger, activeVolumes, _remoteDockerRoot).ToList();
    }

    private Dictionary<string, string> GetActiveVolumeContainers()
    {
        var output = _cli.Run(["ps", "--format", "{{.Names}}|{{.Mounts}}"]);
        if (string.IsNullOrWhiteSpace(output))
            return [];

        var active = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('|', 2);
            if (parts is not [var containerName, var mounts] || string.IsNullOrEmpty(mounts))
                continue;

            foreach (var mount in mounts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!active.TryGetValue(mount, out var list))
                {
                    list = [];
                    active[mount] = list;
                }

                if (!list.Contains(containerName))
                    list.Add(containerName);
            }
        }

        return active.ToDictionary(kv => kv.Key, kv => string.Join(", ", kv.Value), StringComparer.Ordinal);
    }
}

public static class DockerVolumeCatalogParser
{
    private const char Separator = '|';

    public static IEnumerable<VolumeLocation> Parse(
        string? inspectOutput,
        ILogger? logger = null,
        IReadOnlyDictionary<string, string>? activeVolumeContainers = null,
        string? remoteDockerRoot = null)
    {
        if (string.IsNullOrWhiteSpace(inspectOutput))
            return [];

        var result = new List<VolumeLocation>();

        foreach (var line in inspectOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(Separator, 2);
            if (parts is not [var name, var mountpoint])
                continue;

            try
            {
                string? containerName = null;
                var isActive = activeVolumeContainers?.TryGetValue(name, out containerName) ?? false;
                result.Add(remoteDockerRoot is null
                    ? new VolumeLocation(name, VolumePathMapper.ToWindowsPath(mountpoint), isActive, containerName)
                    : RemoteLocation(name, mountpoint, remoteDockerRoot, isActive, containerName));
            }
            catch (ArgumentException ex)
            {
                logger?.LogError($"Parse: skipping volume '{name}': {ex.Message}");
            }
        }

        return result;
    }

    // Remote volumes have no Windows path: file access goes through SSH to the Linux mountpoint.
    private static VolumeLocation RemoteLocation(string name, string mountpoint, string remoteDockerRoot, bool isActive, string? containerName)
    {
        var prefix = remoteDockerRoot.TrimEnd('/') + "/volumes/";
        if (!mountpoint.StartsWith(prefix, StringComparison.Ordinal))
            throw new ArgumentException($"mountpoint '{mountpoint}' is outside '{prefix}'");

        return new VolumeLocation(name, WindowsPath: string.Empty, isActive, containerName, LinuxMountpoint: mountpoint);
    }
}

public static class DockerRootDir
{
    // Docker Engine root differs between hosts (for example /srv/docker), so it is asked, not assumed.
    public static string? Resolve(IDockerCli cli)
    {
        var output = cli.Run("info", "--format", "{{.DockerRootDir}}")?.Trim();
        return string.IsNullOrEmpty(output) ? null : output;
    }
}

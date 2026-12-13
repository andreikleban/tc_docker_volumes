using System.Linq;
using FluentAssertions;
using TotalCommander.DockerPlugin.Docker;
using TotalCommander.DockerPlugin.Volumes;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class RemoteVolumeCatalogTests
{
    [Fact]
    public void Remote_List_KeepsLinuxMountpointAndLeavesWindowsPathEmpty()
    {
        var cli = new FakeCli(volumeLs: "pgdata|/srv/docker/volumes/pgdata/_data\n");
        var catalog = new DockerVolumeCatalog(cli, remoteDockerRoot: "/srv/docker");

        var volume = catalog.List().Single();

        volume.Name.Should().Be("pgdata");
        volume.LinuxMountpoint.Should().Be("/srv/docker/volumes/pgdata/_data");
        volume.WindowsPath.Should().BeEmpty();
    }

    [Fact]
    public void Remote_List_SkipsMountpointOutsideDockerRoot()
    {
        var cli = new FakeCli(volumeLs: "x|/elsewhere/x/_data\n");

        new DockerVolumeCatalog(cli, remoteDockerRoot: "/srv/docker").List().Should().BeEmpty();
    }

    [Fact]
    public void Remote_List_MarksActiveVolumeWithContainerName()
    {
        var cli = new FakeCli(volumeLs: "pgdata|/srv/docker/volumes/pgdata/_data\n", ps: "db|pgdata\n");
        var catalog = new DockerVolumeCatalog(cli, remoteDockerRoot: "/srv/docker");

        var volume = catalog.List().Single();

        volume.IsActive.Should().BeTrue();
        volume.ContainerName.Should().Be("db");
    }

    [Fact]
    public void ResolveDockerRoot_TrimsOutput()
    {
        DockerRootDir.Resolve(new FakeCli(volumeLs: null, info: "/srv/docker\n")).Should().Be("/srv/docker");
    }

    [Fact]
    public void ResolveDockerRoot_ReturnsNullWhenCommandFails()
    {
        DockerRootDir.Resolve(new FakeCli(volumeLs: null, info: null)).Should().BeNull();
    }

    private sealed class FakeCli(string? volumeLs, string? info = null, string? ps = null) : IDockerCli
    {
        public string? Run(params string[] args) => args[0] switch
        {
            "volume" => volumeLs,
            "info" => info,
            "ps" => ps,
            _ => null,
        };

        public string? RunShell(string shellCommand, byte[]? stdin = null) => null;
    }
}

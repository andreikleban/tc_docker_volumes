using System.Collections.Generic;
using System.Text;
using FluentAssertions;
using TotalCommander.DockerPlugin.Docker;
using TotalCommander.DockerPlugin.Remote;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class RemoteDockerCliTests
{
    [Fact]
    public void Run_QuotesDockerArgsAndSendsThemToRemoteSh()
    {
        var session = new RecordingSession(exitCode: 0);
        var cli = new RemoteDockerCli(session);

        cli.Run("volume", "ls", "--format", "{{.Name}}|{{.Mountpoint}}");

        session.Commands.Should().ContainSingle()
            .Which.Should().Be("'docker' 'volume' 'ls' '--format' '{{.Name}}|{{.Mountpoint}}'");
    }

    [Fact]
    public void Run_ReturnsStdoutAsText()
    {
        var cli = new RemoteDockerCli(new RecordingSession(exitCode: 0, stdout: "pgdata|/srv/docker/volumes/pgdata/_data\n"));

        cli.Run("volume", "ls").Should().Be("pgdata|/srv/docker/volumes/pgdata/_data\n");
    }

    [Fact]
    public void Run_ReturnsNullWhenExitCodeIsNonZero()
    {
        var cli = new RemoteDockerCli(new RecordingSession(exitCode: 1));

        cli.Run("ps").Should().BeNull();
    }

    [Fact]
    public void RunShell_SendsCommandUnchangedWithStdin()
    {
        var session = new RecordingSession(exitCode: 0);
        var cli = new RemoteDockerCli(session);

        cli.RunShell("sudo -n base64 /srv/docker/volumes/v/_data/a", Encoding.UTF8.GetBytes("x"));

        session.Commands.Should().ContainSingle().Which.Should().Be("sudo -n base64 /srv/docker/volumes/v/_data/a");
        session.LastStdin.Should().Equal(Encoding.UTF8.GetBytes("x"));
    }

    private sealed class RecordingSession(int exitCode, string stdout = "") : ISshSession
    {
        public List<string> Commands { get; } = [];

        public byte[]? LastStdin { get; private set; }

        public SshResult Execute(string command, byte[]? stdin = null)
        {
            Commands.Add(command);
            LastStdin = stdin;
            return new SshResult(exitCode, Encoding.UTF8.GetBytes(stdout), "");
        }

        public void Dispose()
        {
        }
    }
}

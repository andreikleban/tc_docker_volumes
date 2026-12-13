using FluentAssertions;
using TotalCommander.DockerPlugin.Plugin;
using TotalCommander.DockerPlugin.Remote;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class JournalConsoleTests
{
    [Fact]
    public void Local_RunsDockerLogsFollow_InsideCmdWindowThatStaysOpen()
    {
        var info = LocalJournalConsole.StartInfo("nginx");

        info.FileName.Should().Be("cmd.exe");
        info.Arguments.Should().Be("/k docker logs -f --tail 200 nginx");
        info.UseShellExecute.Should().BeFalse();
    }

    [Fact]
    public void Remote_RunsSshWithQuotedDockerLogsCommand()
    {
        var connection = new RemoteConnection("prod", "by01-docker38", "kleban", 2222, @"C:\k\id");

        var info = RemoteJournalConsole.StartInfo(connection, "nginx");

        info.FileName.Should().Be("cmd.exe");
        info.Arguments.Should().Be(
            @"/k ssh.exe -t -o ConnectTimeout=5 -o ServerAliveInterval=15 -p 2222 -i ""C:\k\id"" kleban@by01-docker38 'docker' 'logs' '-f' '--tail' '200' 'nginx'");
    }

    [Fact]
    public void Remote_KeepsPasswordAndHostKeyPromptsEnabled()
    {
        var info = RemoteJournalConsole.StartInfo(new RemoteConnection("prod", "h", null), "nginx");

        info.Arguments.Should().NotContain("BatchMode");
        info.Arguments.Should().Contain("-t ");
    }

    [Fact]
    public void SshPlugin_SessionStaysNonInteractive()
    {
        SshArguments.Build(new RemoteConnection("prod", "h", null)).Should().Contain("BatchMode=yes");
    }
}

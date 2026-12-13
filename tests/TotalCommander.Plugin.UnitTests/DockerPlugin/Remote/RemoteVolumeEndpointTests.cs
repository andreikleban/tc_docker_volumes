using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FluentAssertions;
using TotalCommander.DockerPlugin.Remote;
using TotalCommander.DockerPlugin.Volumes;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class RemoteVolumeEndpointTests
{
    private const string Root = "/srv/docker/volumes/pgdata/_data";

    [Fact]
    public void List_ParsesFindOutputWithNulSeparator()
    {
        var session = new FakeSession((_, _) => Ok("d\t0\tsub\0f\t12\tREADME\0"));
        var endpoint = new RemoteVolumeEndpoint(session, Root);

        var entries = endpoint.List(Root).ToList();

        entries.Select(e => e.Name).Should().Equal("sub", "README");
    }

    [Fact]
    public void DeleteFile_RejectsParentTraversalBeforeAnyCommand()
    {
        var session = new FakeSession((_, _) => Ok(""));
        var endpoint = new RemoteVolumeEndpoint(session, Root);

        var act = () => endpoint.DeleteFile(Root + "/../../../etc/passwd");

        act.Should().Throw<ArgumentException>();
        session.Commands.Should().BeEmpty();
    }

    [Fact]
    public void List_WhenSudoRequiresPassword_ThrowsWithHint()
    {
        var session = new FakeSession((_, _) => new SshResult(1, [], "sudo: a password is required"));
        var endpoint = new RemoteVolumeEndpoint(session, Root);

        var act = () => endpoint.List(Root).ToList();

        act.Should().Throw<RemoteVolumeException>().WithMessage("*NOPASSWD*");
    }

    [Fact]
    public void WriteAll_WhenSessionDropsMidTransfer_DoesNotLeaveTarget()
    {
        // Content is sent through stdin; the session drops on the first chunk.
        var session = new FakeSession((_, stdin) =>
            stdin is not null ? throw new RemoteUnavailableException("dropped") : new SshResult(1, [], ""));
        var endpoint = new RemoteVolumeEndpoint(session, Root);

        var act = () => endpoint.WriteAll(Root + "/a.txt", new MemoryStream([1, 2, 3]), overwrite: false);

        act.Should().Throw<RemoteUnavailableException>();
        session.TargetCreated.Should().BeFalse();
    }

    [Fact]
    public void WriteAll_SendsContentInChunksThenMovesIntoPlace()
    {
        // Only the existence probe ("test -e") reports "absent"; chunk writes and mv succeed.
        var session = new FakeSession((command, _) => command.Contains("'test'") ? new SshResult(1, [], "") : Ok(""));
        var endpoint = new RemoteVolumeEndpoint(session, Root);
        var content = new byte[600 * 1024];

        var result = endpoint.WriteAll(Root + "/big.bin", new MemoryStream(content), overwrite: false);

        result.Should().Be(TotalCommander.Plugin.FileSystem.Interface.Extensions.Models.CopyResult.Success);
        session.ChunkCount.Should().Be(3);
        session.TargetCreated.Should().BeTrue();
    }

    private static SshResult Ok(string stdout) => new(0, Encoding.UTF8.GetBytes(stdout), "");

    private sealed class FakeSession(Func<string, byte[]?, SshResult> respond) : ISshSession
    {
        public List<string> Commands { get; } = [];

        public int ChunkCount { get; private set; }

        public bool TargetCreated => Commands.Any(c => c.Contains("'mv'"));

        public SshResult Execute(string command, byte[]? stdin = null)
        {
            Commands.Add(command);
            if (stdin is not null)
                ChunkCount++;

            return respond(command, stdin);
        }

        public void Dispose()
        {
        }
    }
}

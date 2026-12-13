using System;
using System.Text;
using FluentAssertions;
using TotalCommander.DockerPlugin.Remote;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class SshSessionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public void Execute_ReturnsExitCodeAndBinaryStdout()
    {
        var transport = new FakeSshTransport(_ => (new byte[] { 0x00, 0xFF, 0x0A }, 0, ""));
        using var session = new SshSession(() => transport, Timeout, () => "MARK");

        var result = session.Execute("cat x");

        result.ExitCode.Should().Be(0);
        result.Stdout.Should().Equal(0x00, 0xFF, 0x0A);
    }

    [Fact]
    public void Execute_ReturnsNonZeroExitCodeWithoutDroppingSession()
    {
        var opened = 0;
        var transport = new FakeSshTransport(_ => (Encoding.UTF8.GetBytes("nope"), 3, "err text"));
        using var session = new SshSession(() => { opened++; return transport; }, Timeout, () => "MARK");

        var result = session.Execute("false");

        result.ExitCode.Should().Be(3);
        result.Stderr.Should().Be("err text");
        session.Execute("false");
        opened.Should().Be(1);
    }

    [Fact]
    public void Execute_WhenTransportExitsBeforeMarker_ThrowsRemoteUnavailable()
    {
        using var session = new SshSession(FakeSshTransport.ExitsImmediately, Timeout, () => "MARK");

        var act = () => session.Execute("ls");

        act.Should().Throw<RemoteUnavailableException>();
    }

    [Fact]
    public void Execute_AfterDrop_ReopensTransportOnNextCall()
    {
        var opened = 0;
        using var session = new SshSession(() => { opened++; return FakeSshTransport.ExitsImmediately(); }, Timeout, () => "MARK");

        Assert.Throws<RemoteUnavailableException>(() => session.Execute("a"));
        Assert.Throws<RemoteUnavailableException>(() => session.Execute("b"));

        opened.Should().Be(2);
    }

    [Fact]
    public void Execute_WhenNoMarkerWithinTimeout_ThrowsAndDropsTransport()
    {
        var opened = 0;
        var hung = new FakeSshTransport(_ => null);
        using var session = new SshSession(() => { opened++; return hung; }, TimeSpan.FromMilliseconds(300), () => "MARK");

        var act = () => session.Execute("sleep 60");

        act.Should().Throw<RemoteUnavailableException>().WithMessage("*timeout*");
    }

    [Fact]
    public void Execute_SendsStdinAsBase64ThroughPipeline()
    {
        string? seen = null;
        var transport = new FakeSshTransport(line =>
        {
            seen = line;
            return (Array.Empty<byte>(), 0, "");
        });
        using var session = new SshSession(() => transport, Timeout, () => "MARK");

        session.Execute("cat > f", Encoding.UTF8.GetBytes("hi"));

        seen.Should().Contain("base64 -d");
        seen.Should().Contain("aGk=");
    }
}

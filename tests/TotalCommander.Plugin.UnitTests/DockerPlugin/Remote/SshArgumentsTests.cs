using FluentAssertions;
using TotalCommander.DockerPlugin.Remote;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class SshArgumentsTests
{
    [Fact]
    public void Build_AddsBatchModeTimeoutAndNoTty()
    {
        var args = SshArguments.Build(new RemoteConnection("p", "by01-docker38", null));

        args.Should().Contain("-o BatchMode=yes");
        args.Should().Contain("-o ConnectTimeout=5");
        args.Should().Contain("-T");
        args.Should().EndWith("by01-docker38 sh");
    }

    [Fact]
    public void Build_NeverIncludesAcceptNew()
    {
        SshArguments.Build(new RemoteConnection("p", "h", null)).Should().NotContain("accept-new");
    }

    [Fact]
    public void Build_AddsPortAndIdentityAndUserWhenSet()
    {
        var args = SshArguments.Build(new RemoteConnection("p", "h", "kleban", 2222, @"C:\k\id"));

        args.Should().Contain("-p 2222");
        args.Should().Contain("-i \"C:\\k\\id\"");
        args.Should().EndWith("kleban@h sh");
    }

    [Fact]
    public void Build_OmitsPortFlagForDefaultPort()
    {
        SshArguments.Build(new RemoteConnection("p", "h", null, 22)).Should().NotContain("-p ");
    }
}

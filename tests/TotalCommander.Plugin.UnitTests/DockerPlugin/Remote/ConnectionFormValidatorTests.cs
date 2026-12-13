using System;
using System.IO;
using FluentAssertions;
using TotalCommander.DockerPlugin.Remote;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class ConnectionFormValidatorTests
{
    [Fact]
    public void Validate_RequiresHost()
    {
        var errors = ConnectionFormValidator.Validate(new ConnectionForm("prod", "", "", "22", ""), existing: []);

        errors.Should().Contain(e => e.Contains("Host"));
    }

    [Fact]
    public void Validate_RejectsHostWithSpaces()
    {
        ConnectionFormValidator.Validate(new ConnectionForm("p", "bad host", "", "22", ""), existing: [])
            .Should().Contain(e => e.Contains("spaces"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("70000")]
    [InlineData("abc")]
    public void Validate_RejectsPortOutOfRange(string port)
    {
        ConnectionFormValidator.Validate(new ConnectionForm("p", "h", "", port, ""), existing: [])
            .Should().Contain(e => e.Contains("Port"));
    }

    [Fact]
    public void Validate_RejectsMissingIdentityFile()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        ConnectionFormValidator.Validate(new ConnectionForm("p", "h", "", "22", missing), existing: [])
            .Should().Contain(e => e.Contains("Identity file"));
    }

    [Fact]
    public void Validate_RejectsDuplicateName()
    {
        ConnectionFormValidator.Validate(
                new ConnectionForm("PROD", "h", "", "22", ""),
                existing: [new RemoteConnection("prod", "h", null)])
            .Should().Contain(e => e.Contains("already exists"));
    }

    [Fact]
    public void Validate_AcceptsValidForm()
    {
        ConnectionFormValidator.Validate(new ConnectionForm("p", "by01-docker38", "", "22", ""), existing: [])
            .Should().BeEmpty();
    }

    [Fact]
    public void ToConnection_MapsBlankOptionalFieldsToNull()
    {
        var connection = ConnectionFormValidator.ToConnection(new ConnectionForm(" p ", " h ", "  ", "2222", ""));

        connection.Should().Be(new RemoteConnection("p", "h", null, 2222, null));
    }
}

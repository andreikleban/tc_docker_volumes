using System;
using System.IO;
using FluentAssertions;
using TotalCommander.DockerPlugin.Remote;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class ConnectionStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");

    public void Dispose()
    {
        if (File.Exists(_path))
            File.Delete(_path);
    }

    [Fact]
    public void Save_then_Load_roundtrips_all_fields()
    {
        var store = new ConnectionStore(_path);
        var items = new[] { new RemoteConnection("prod", "by01-docker38", "kleban", 2222, @"C:\keys\id") };

        store.Save(items);

        store.Load().Should().BeEquivalentTo(items);
    }

    [Fact]
    public void Load_ReturnsEmpty_WhenFileMissing()
    {
        new ConnectionStore(_path).Load().Should().BeEmpty();
    }

    [Fact]
    public void Load_ReturnsEmpty_WhenFileIsCorrupt()
    {
        File.WriteAllText(_path, "{ not json");

        new ConnectionStore(_path).Load().Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"bad\name")]
    public void ValidateName_RejectsEmptyOrBackslash(string name)
    {
        ConnectionStore.ValidateName(name, existing: []).Should().NotBeNull();
    }

    [Fact]
    public void ValidateName_RejectsDuplicateNameCaseInsensitively()
    {
        ConnectionStore.ValidateName("PROD", existing: [new RemoteConnection("prod", "h", null)]).Should().NotBeNull();
    }

    [Fact]
    public void ValidateName_AcceptsUniqueName()
    {
        ConnectionStore.ValidateName("staging", existing: [new RemoteConnection("prod", "h", null)]).Should().BeNull();
    }
}

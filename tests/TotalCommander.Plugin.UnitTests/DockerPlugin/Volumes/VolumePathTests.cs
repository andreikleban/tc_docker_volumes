using FluentAssertions;
using TotalCommander.DockerPlugin.Volumes;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Volumes;

public class VolumePathTests
{
    [Fact]
    public void Parse_ShouldReturnNullVolume_WhenRootPath()
    {
        // Act
        var path = VolumePath.Parse(@"\");

        // Assert
        path.VolumeName.Should().BeNull();
        path.RelativePath.Should().BeEmpty();
    }

    [Fact]
    public void Parse_ShouldSplitVolumeNameAndRelativePath()
    {
        // Act
        var path = VolumePath.Parse(@"\app\sub\file.txt");

        // Assert
        path.VolumeName.Should().Be("app");
        path.RelativePath.Should().Be(@"sub\file.txt");
    }

    [Fact]
    public void Parse_ShouldReturnEmptyRelativePath_WhenVolumeRootRequested()
    {
        // Act
        var path = VolumePath.Parse(@"\app");

        // Assert
        path.VolumeName.Should().Be("app");
        path.RelativePath.Should().BeEmpty();
    }

    [Fact]
    public void Parse_ShouldKeepWhitespace_InVolumeName()
    {
        // Act
        var path = VolumePath.Parse(@"\ notes \a.txt");

        // Assert
        path.VolumeName.Should().Be(" notes ");
        path.RelativePath.Should().Be("a.txt");
    }
}

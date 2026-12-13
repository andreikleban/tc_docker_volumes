using FluentAssertions;
using TotalCommander.DockerPlugin.Plugin;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class ContainerLayoutTests
{
    [Fact]
    public void FilesRest_MapsFilesFolder_ToContainerRoot()
    {
        ContainerLayout.FilesRest(@"\nginx\Файлы").Should().Be(@"\nginx");
    }

    [Fact]
    public void FilesRest_KeepsTheRestOfThePath_UnderContainer()
    {
        ContainerLayout.FilesRest(@"\nginx\Файлы\etc\hosts").Should().Be(@"\nginx\etc\hosts");
    }

    [Fact]
    public void FilesRest_IsNull_OutsideFilesFolder()
    {
        ContainerLayout.FilesRest(@"\nginx").Should().BeNull();
        ContainerLayout.FilesRest(@"\nginx\Журнал").Should().BeNull();
        ContainerLayout.FilesRest(@"\nginx\etc").Should().BeNull();
    }

    [Fact]
    public void IsJournal_IsTrue_OnlyForJournalDirectlyUnderContainer()
    {
        ContainerLayout.IsJournal(@"\nginx\Журнал", out var container).Should().BeTrue();
        container.Should().Be("nginx");

        ContainerLayout.IsJournal(@"\nginx\журнал", out _).Should().BeTrue();
        ContainerLayout.IsJournal(@"\nginx\Журнал\x", out _).Should().BeFalse();
        ContainerLayout.IsJournal(@"\nginx", out _).Should().BeFalse();
    }

    [Fact]
    public void IsContainerRoot_IsTrue_OnlyForSingleSegment()
    {
        ContainerLayout.IsContainerRoot(@"\nginx").Should().BeTrue();
        ContainerLayout.IsContainerRoot(@"\nginx\Файлы").Should().BeFalse();
    }

    [Theory]
    [InlineData("nginx")]
    [InlineData("my_app.1")]
    [InlineData("web-2")]
    public void IsValidName_AcceptsDockerNames(string name)
    {
        ContainerLayout.IsValidName(name).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("-x")]
    [InlineData("a b")]
    [InlineData("a&b")]
    [InlineData("x;rm")]
    public void IsValidName_RejectsAnythingThatCouldReachACommandLine(string name)
    {
        ContainerLayout.IsValidName(name).Should().BeFalse();
    }
}

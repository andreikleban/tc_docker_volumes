using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using TotalCommander.DockerPlugin.Commander.Docker;
using TotalCommander.DockerPlugin.Plugin;
using TotalCommander.DockerPlugin.Plugin.Models;
using TotalCommander.DockerPlugin.Volumes;
using TotalCommander.Plugin.FileSystem.Interface.Extensions;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using TotalCommander.Plugin.FileSystem.Native.Bridge.Models;
using Xunit;
using DockerPathType = TotalCommander.DockerPlugin.Infrastructure.Path.Path;
using DockerPluginType = TotalCommander.DockerPlugin.Plugin.DockerPlugin;
using ModelEntry = TotalCommander.Plugin.FileSystem.Models.Entry;
using ModelDirectoryEntry = TotalCommander.Plugin.FileSystem.Models.Directory;
using ModelFileEntry = TotalCommander.Plugin.FileSystem.Models.File;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Volumes;

public class DockerPluginRoutingTests : IDisposable
{
    private readonly string _volumeData = Path.Combine(Path.GetTempPath(), "tc-routing-tests", Guid.NewGuid().ToString("N"));

    private readonly FakeExecutor _executor = new();

    private readonly FakeCatalog _catalog;

    private readonly FakeJournal _journal = new();

    private readonly DockerPluginType _plugin;

    public DockerPluginRoutingTests()
    {
        Directory.CreateDirectory(_volumeData);
        _catalog = new FakeCatalog([new VolumeLocation("app", _volumeData)]);
        _plugin = new DockerPluginType(_executor, _catalog, new VolumeFileSystem(), _journal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_volumeData))
            Directory.Delete(_volumeData, recursive: true);
    }

    [Fact]
    public void EnumerateEntries_ShouldListContainersAndVolumesFolders_AtRoot()
    {
        // Act
        var names = _plugin.EnumerateEntries(@"\").Select(e => e.Name).ToList();

        // Assert
        names.Should().BeEquivalentTo(new[] { "containers", "volumes" });
    }

    [Fact]
    public void EnumerateEntries_ShouldListContainers_InsideContainersFolder()
    {
        // Act
        var names = _plugin.EnumerateEntries(@"\containers").Select(e => e.Name).ToList();

        // Assert
        names.Should().ContainSingle().Which.Should().Be("nginx");
    }

    [Fact]
    public void EnumerateEntries_ShouldListVolumeDisplayNames_InsideVolumesFolder()
    {
        // Act
        var names = _plugin.EnumerateEntries(@"\volumes").Select(e => e.Name).ToList();

        // Assert
        names.Should().ContainSingle().Which.Should().Be("app");
    }

    [Fact]
    public void EnumerateEntries_ShouldListVolumeFiles_InsideVolume()
    {
        // Arrange
        File.WriteAllText(Path.Combine(_volumeData, "data.txt"), "x");

        // Act
        var names = _plugin.EnumerateEntries(@"\volumes\app").Select(e => e.Name).ToList();

        // Assert
        names.Should().ContainSingle().Which.Should().Be("data.txt");
    }

    [Fact]
    public void EnumerateEntries_ShouldUseContainerExecutor_ForFilesPath()
    {
        // Act
        _plugin.EnumerateEntries(@"\containers\nginx\Файлы\etc");

        // Assert
        _executor.EnumeratedContainers.Should().ContainSingle().Which.Should().Be("nginx");
        _executor.EnumeratedPaths.Should().ContainSingle().Which.Should().Be("/etc");
    }

    [Fact]
    public void EnumerateEntries_ShouldListFilesFolderAndJournal_InsideContainer()
    {
        // Act
        var entries = _plugin.EnumerateEntries(@"\containers\nginx").ToList();

        // Assert
        entries.Select(e => e.Name).Should().Equal("Файлы", "Журнал");
        entries[0].Should().BeOfType<ModelDirectoryEntry>();
        entries[1].Should().BeOfType<ModelFileEntry>();
        _executor.EnumeratedContainers.Should().BeEmpty();
    }

    [Fact]
    public void EnumerateEntries_ShouldListContainerRoot_ForFilesFolder()
    {
        // Act
        _plugin.EnumerateEntries(@"\containers\nginx\Файлы");

        // Assert
        _executor.EnumeratedPaths.Should().ContainSingle().Which.Should().Be("/");
    }

    [Fact]
    public void Files_DeleteAndCreate_ReachContainerFilesOnly()
    {
        // Act
        ((IFileHub)_plugin).Delete(@"\containers\nginx\Файлы\tmp.txt");
        ((IFileHub)_plugin).Create(@"\containers\nginx\Файлы\new.txt");

        // Assert
        _executor.Calls.Should().Equal("DeleteFile /tmp.txt", "CreateFile /new.txt");
    }

    [Fact]
    public void Journal_IsReadOnly_NothingIsSentToContainer()
    {
        const string journal = @"\containers\nginx\Журнал";

        // Act
        ((IFileHub)_plugin).Delete(journal);
        ((IFileHub)_plugin).Create(journal);
        ((IDirectoryHub)_plugin).Delete(journal);
        var renamed = _plugin.Rename(journal, @"\containers\nginx\Файлы\copy.log", overwrite: true);
        var copied = _plugin.Copy(journal, @"C:\tmp\copy.log", overwrite: true, Direction.Out);
        var executed = _plugin.Execute(journal, "ls");

        // Assert
        renamed.Should().Be(CopyResult.Error);
        copied.Should().Be(CopyResult.Error);
        executed.Should().Be(ExecuteResult.Error);
        _executor.Calls.Should().BeEmpty();
    }

    [Fact]
    public void Journal_Open_OpensConsoleForContainer_AndDoesNotCopyTheFile()
    {
        // Act
        ((IFileHub)_plugin).Open(@"\containers\nginx\Журнал");

        // Assert
        _journal.Opened.Should().Equal("nginx");
        _executor.Calls.Should().BeEmpty();
    }

    [Fact]
    public void ContainerRoot_CannotBeModified()
    {
        // Act
        ((IFileHub)_plugin).Delete(@"\containers\nginx");
        var result = _plugin.Execute(@"\containers\nginx", "ls");

        // Assert
        _executor.Calls.Should().BeEmpty();
        result.Should().Be(ExecuteResult.Error);
    }

    [Fact]
    public void IFileHub_Create_ShouldCreateFile_InsideVolume()
    {
        // Act
        ((IFileHub)_plugin).Create(@"\volumes\app\new.txt");

        // Assert
        File.Exists(Path.Combine(_volumeData, "new.txt")).Should().BeTrue();
    }

    [Fact]
    public void IFileHub_Delete_ShouldRemoveVolumeFile()
    {
        // Arrange
        var file = Path.Combine(_volumeData, "data.txt");
        File.WriteAllText(file, "temp");

        // Act
        ((IFileHub)_plugin).Delete(@"\volumes\app\data.txt");

        // Assert
        File.Exists(file).Should().BeFalse();
    }

    [Fact]
    public void IDirectoryHub_Delete_ShouldRemoveEmptyVolumeDirectory_AndKeepNonEmpty()
    {
        // Arrange
        var emptyDir = Path.Combine(_volumeData, "empty");
        var nonEmptyDir = Path.Combine(_volumeData, "nonempty");
        Directory.CreateDirectory(emptyDir);
        Directory.CreateDirectory(nonEmptyDir);
        File.WriteAllText(Path.Combine(nonEmptyDir, "keep.txt"), "precious");

        // Act
        ((IDirectoryHub)_plugin).Delete(@"\volumes\app\empty");
        ((IDirectoryHub)_plugin).Delete(@"\volumes\app\nonempty");

        // Assert
        Directory.Exists(emptyDir).Should().BeFalse();
        File.ReadAllText(Path.Combine(nonEmptyDir, "keep.txt")).Should().Be("precious");
    }

    [Fact]
    public void Move_FromVolume_ShouldCopyAndKeepSource()
    {
        // Arrange
        var source = Path.Combine(_volumeData, "m.txt");
        File.WriteAllText(source, "moved-payload");
        var local = Path.Combine(Path.GetTempPath(), "tc-routing-move-" + Guid.NewGuid().ToString("N") + ".txt");

        try
        {
            // Act
            var result = _plugin.Move(@"\volumes\app\m.txt", local, overwrite: true, Direction.Out);

            // Assert
            result.Should().Be(CopyResult.Success);
            File.ReadAllText(local).Should().Be("moved-payload");
            File.Exists(source).Should().BeTrue();
        }
        finally
        {
            File.Delete(local);
        }
    }

    [Fact]
    public void Execute_ShouldReturnError_ForVolumePath()
    {
        // Act
        var result = _plugin.Execute(@"\volumes\app", "ls");

        // Assert
        result.Should().Be(ExecuteResult.Error);
    }

    [Fact]
    public void Copy_ShouldCopyLocalFile_IntoVolume_WhenDirectionIn()
    {
        // Arrange
        var local = Path.Combine(Path.GetTempPath(), "tc-routing-src-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(local, "payload");

        try
        {
            // Act
            var result = _plugin.Copy(local, @"\volumes\app\copied.txt", overwrite: true, Direction.In);

            // Assert
            result.Should().Be(CopyResult.Success);
            File.ReadAllText(Path.Combine(_volumeData, "copied.txt")).Should().Be("payload");
        }
        finally
        {
            File.Delete(local);
        }
    }

    [Fact]
    public void ExtractIcon_ShouldReturnDifferentIcons_ForContainerAndVolume_AndZeroForNestedPaths()
    {
        // Act
        var rootIcon = _plugin.ExtractIcon(@"\", small: true);
        var parentIcon = _plugin.ExtractIcon(@"\..", small: true);
        var containerIcon = _plugin.ExtractIcon(@"\containers\nginx", small: true);
        var volumeIcon = _plugin.ExtractIcon(@"\volumes\app", small: true);
        var nestedIcon = _plugin.ExtractIcon(@"\volumes\app\file.txt", small: true);
        var containersFolderIcon = _plugin.ExtractIcon(@"\containers", small: true);
        var volumesFolderIcon = _plugin.ExtractIcon(@"\volumes", small: true);

        // Assert
        parentIcon.Should().Be(IntPtr.Zero);
        nestedIcon.Should().Be(IntPtr.Zero);

        if (OperatingSystem.IsWindows())
        {
            rootIcon.Should().NotBe(IntPtr.Zero);
            containersFolderIcon.Should().NotBe(IntPtr.Zero);
            volumesFolderIcon.Should().NotBe(IntPtr.Zero);
            containerIcon.Should().NotBe(IntPtr.Zero);
            volumeIcon.Should().NotBe(IntPtr.Zero);
            containersFolderIcon.Should().NotBe(volumesFolderIcon);
            containerIcon.Should().NotBe(volumeIcon);
        }
    }

    private sealed class FakeCatalog(IEnumerable<VolumeLocation> volumes) : IVolumeCatalog
    {
        public int ListCalls { get; private set; }

        public IEnumerable<VolumeLocation> List()
        {
            ListCalls++;
            return volumes;
        }
    }

    [Fact]
    public void ExtractIcon_ShouldReturnJournalIcon_ForJournalFile()
    {
        // Act
        var journalIcon = _plugin.ExtractIcon(@"\containers\nginx\Журнал", small: true);
        var containerIcon = _plugin.ExtractIcon(@"\containers\nginx", small: true);

        // Assert
        if (OperatingSystem.IsWindows())
        {
            journalIcon.Should().NotBe(IntPtr.Zero);
            journalIcon.Should().NotBe(containerIcon);
        }
    }

    private sealed class FakeJournal : IJournalConsole
    {
        public List<string> Opened { get; } = [];

        public void Open(string container) => Opened.Add(container);
    }

    private sealed class FakeExecutor : IDockerExecutor
    {
        public List<string> EnumeratedContainers { get; } = [];

        public List<string> EnumeratedPaths { get; } = [];

        // Every call that reaches the container, e.g. "DeleteFile /tmp.txt".
        public List<string> Calls { get; } = [];

        public IEnumerable<Container> EnumerateContainers() => [new Container("nginx")];

        public IEnumerable<ModelEntry> EnumerateContainer(DockerPathType path)
        {
            EnumeratedContainers.Add(path.Container!.Name);
            EnumeratedPaths.Add(path.LocalPath!);
            return [];
        }

        public void CreateFile(DockerPathType path) => Calls.Add("CreateFile " + path.LocalPath);
        public void DeleteFile(DockerPathType path) => Calls.Add("DeleteFile " + path.LocalPath);
        public void DeleteDirectory(DockerPathType path) => Calls.Add("DeleteDirectory " + path.LocalPath);
        public void CreateDirectory(DockerPathType path) => Calls.Add("CreateDirectory " + path.LocalPath);
        public ExecuteResult Execute(DockerPathType path, string command) => ExecuteResult.Success;
        public CopyResult Copy(DockerPathType source, DockerPathType destination, bool overwrite, Direction direction)
        {
            Calls.Add("Copy " + source.LocalPath);
            return CopyResult.Success;
        }
        public CopyResult Move(DockerPathType source, DockerPathType destination, bool overwrite, Direction direction) => CopyResult.Success;
        public CopyResult Rename(DockerPathType source, DockerPathType destination, bool overwrite) => CopyResult.Success;
    }
}



using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using TotalCommander.DockerPlugin.Commander.Docker;
using TotalCommander.DockerPlugin.Plugin;
using TotalCommander.DockerPlugin.Plugin.Models;
using TotalCommander.DockerPlugin.Remote;
using TotalCommander.DockerPlugin.Volumes;
using TotalCommander.Plugin.FileSystem.Interface.Extensions;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using TotalCommander.Plugin.FileSystem.Native.Bridge.Models;
using Xunit;
using DockerPathType = TotalCommander.DockerPlugin.Infrastructure.Path.Path;
using DockerPluginType = TotalCommander.DockerPlugin.Plugin.DockerPlugin;
using ModelEntry = TotalCommander.Plugin.FileSystem.Models.Entry;
using ModelFile = TotalCommander.Plugin.FileSystem.Models.File;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class DockerRootRoutingTests
{
    private const string Machine = "LOCALPC";
    private const string ConnectItem = "Connect to remote docker...";

    [Fact]
    public void Root_ListsMachine_ConnectItem_AndSavedConnections()
    {
        var root = Build(connections: [new RemoteConnection("prod", "h", null)]);

        root.EnumerateEntries(@"\").Select(e => e.Name).Should().Equal(Machine, ConnectItem, "prod");
    }

    [Fact]
    public void MachineNode_ListsLocalContainersAndVolumesFolders()
    {
        var root = Build();

        root.EnumerateEntries($@"\{Machine}").Select(e => e.Name).Should().Equal("containers", "volumes");
    }

    [Fact]
    public void UnknownNode_ListsNothing()
    {
        Build().EnumerateEntries(@"\nope").Should().BeEmpty();
    }

    [Fact]
    public void OpenConnectItem_ShowsDialog_AndSavesReturnedConnection()
    {
        var store = new MemoryStore();
        var dialog = new FakeDialog(new RemoteConnection("new", "h", null));
        var host = new FakeHost();
        var root = Build(store: store, dialog: dialog, host: host);

        ((IFileHub)root).Open($@"\{ConnectItem}");

        dialog.ShowCount.Should().Be(1);
        store.Saved.Should().ContainSingle(c => c.Name == "new");
        host.RefreshCount.Should().Be(1);
    }

    [Fact]
    public void OpenConnectItem_WhenDialogCancelled_SavesNothing()
    {
        var store = new MemoryStore();
        var host = new FakeHost();
        var root = Build(store: store, dialog: new FakeDialog(null), host: host);

        ((IFileHub)root).Open($@"\{ConnectItem}");

        store.Saved.Should().BeEmpty();
        host.RefreshCount.Should().Be(0);
    }

    [Fact]
    public void RemoteNode_ListsContainersAndVolumesFolders()
    {
        var root = Build(connections: [new RemoteConnection("prod", "h", null)]);

        root.EnumerateEntries(@"\prod").Select(e => e.Name).Should().Equal("containers", "volumes");
    }

    [Fact]
    public void RemoteVolume_ListsFilesThroughEndpoint()
    {
        var endpoint = new FakeEndpoint();
        var root = Build(connections: [new RemoteConnection("prod", "h", null)], endpoint: endpoint);

        root.EnumerateEntries(@"\prod\volumes\pgdata").Select(e => e.Name).Should().Equal("a.txt");
        endpoint.ListedDirectories.Should().Contain("/srv/docker/volumes/pgdata/_data");
    }

    [Fact]
    public void Root_ListsSavedConnectionsAsFiles_AndMarksThemAsSymlinks()
    {
        var root = Build(connections: [new RemoteConnection("prod", "h", null)]);

        var prod = root.EnumerateEntries(@"\").Single(e => e.Name == "prod");
        prod.Should().BeOfType<ModelFile>();
        root.IsSymlink(@"\prod").Should().BeTrue();
        root.IsSymlink($@"\{Machine}").Should().BeFalse();
        root.IsSymlink($@"\{ConnectItem}").Should().BeFalse();
    }

    [Fact]
    public void DeleteConnectionFile_RemovesFromStore_AndSendsNothingToServer()
    {
        var store = new MemoryStore([new RemoteConnection("prod", "h", null), new RemoteConnection("stage", "h2", null)]);
        var executor = new FakeExecutor();
        var endpoint = new FakeEndpoint();
        var root = Build(
            store: store,
            endpoint: endpoint,
            remoteFactory: _ => new RemoteNodePlugin(executor, new FakeCatalog(), _ => endpoint, _ => endpoint));

        ((IFileHub)root).Delete(@"\prod");

        store.Load().Select(c => c.Name).Should().Equal("stage");
        executor.DeletedDirectories.Should().BeEmpty();
        endpoint.DeletedFiles.Should().BeEmpty();
        endpoint.DeletedDirectories.Should().BeEmpty();
    }

    [Fact]
    public void RemoteVolume_DeleteFile_UsesLinuxMountpoint()
    {
        var endpoint = new FakeEndpoint();
        var root = Build(connections: [new RemoteConnection("prod", "h", null)], endpoint: endpoint);

        ((IFileHub)root).Delete(@"\prod\volumes\pgdata\old.txt");

        endpoint.DeletedFiles.Should().Equal("/srv/docker/volumes/pgdata/_data/old.txt");
    }

    [Fact]
    public void RemoteVolume_MoveOut_CopiesAndKeepsRemoteSource()
    {
        var endpoint = new FakeEndpoint();
        var root = Build(connections: [new RemoteConnection("prod", "h", null)], endpoint: endpoint);
        var target = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tc-remote-move-" + Guid.NewGuid().ToString("N") + ".txt");

        try
        {
            var result = root.Move(@"\prod\volumes\pgdata\a.txt", target, overwrite: true, Direction.Out);

            result.Should().Be(CopyResult.Success);
            endpoint.DeletedFiles.Should().BeEmpty();
        }
        finally
        {
            System.IO.File.Delete(target);
        }
    }

    [Fact]
    public void RemoteNode_WhenHostUnavailable_ListsNothingInsteadOfThrowing()
    {
        var root = Build(
            connections: [new RemoteConnection("prod", "h", null)],
            remoteFactory: _ => throw new RemoteUnavailableException("no route to host"));

        root.EnumerateEntries(@"\prod\volumes").Should().BeEmpty();
    }

    [Fact]
    public void Copy_FromRemoteVolume_ToWindowsFile_StreamsContentThroughEndpoint()
    {
        var root = Build(connections: [new RemoteConnection("prod", "h", null)]);
        var target = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tc-remote-copy-" + Guid.NewGuid().ToString("N") + ".txt");

        try
        {
            var result = root.Copy(@"\prod\volumes\pgdata\a.txt", target, overwrite: true, Direction.Out);

            result.Should().Be(CopyResult.Success);
            System.IO.File.ReadAllText(target).Should().Be("payload");
        }
        finally
        {
            System.IO.File.Delete(target);
        }
    }

    [Fact]
    public void ConnectItem_CannotBeExecuted()
    {
        var root = Build();

        root.Execute($@"\{ConnectItem}", "ls").Should().Be(ExecuteResult.Error);
    }

    [Fact]
    public void RemoteContainer_ListsFilesAndJournal_AndJournalOpensConsoleOfThatNode()
    {
        var journal = new FakeJournal();
        var executor = new FakeExecutor();
        var root = Build(
            connections: [new RemoteConnection("prod", "h", null)],
            remoteFactory: _ => new RemoteNodePlugin(executor, new FakeCatalog(), _ => new FakeEndpoint(), _ => new FakeEndpoint(), journal));

        root.EnumerateEntries(@"\prod\containers\nginx").Select(e => e.Name).Should().Equal("Файлы", "Журнал");

        ((IFileHub)root).Open(@"\prod\containers\nginx\Журнал");

        journal.Opened.Should().Equal("nginx");
        executor.Copied.Should().BeEmpty();
    }

    private static DockerRoot Build(
        IReadOnlyList<RemoteConnection>? connections = null,
        MemoryStore? store = null,
        FakeDialog? dialog = null,
        FakeEndpoint? endpoint = null,
        Func<RemoteConnection, RemoteNodePlugin>? remoteFactory = null,
        FakeHost? host = null)
    {
        store ??= new MemoryStore(connections ?? []);
        endpoint ??= new FakeEndpoint();
        remoteFactory ??= _ => new RemoteNodePlugin(new FakeExecutor(), new FakeCatalog(), _ => endpoint, _ => endpoint);

        var local = new DockerPluginType(new FakeExecutor(), new FakeCatalog(), new VolumeFileSystem());

        return new DockerRoot(local, store, dialog ?? new FakeDialog(null), remoteFactory, machineName: Machine, host: host);
    }

    private sealed class FakeJournal : IJournalConsole
    {
        public List<string> Opened { get; } = [];

        public void Open(string container) => Opened.Add(container);
    }

    private sealed class FakeHost : IPluginHost
    {
        public int RefreshCount { get; private set; }

        public void ReportProgress(string source, string target, int percent) { }

        public void RefreshPanel() => RefreshCount++;
    }

    private sealed class MemoryStore(IReadOnlyList<RemoteConnection>? initial = null) : IConnectionStore
    {
        private List<RemoteConnection> _items = [.. initial ?? []];

        public List<RemoteConnection> Saved { get; } = [];

        public IReadOnlyList<RemoteConnection> Load() => _items;

        public void Save(IReadOnlyList<RemoteConnection> connections)
        {
            _items = [.. connections];
            Saved.AddRange(connections.Where(c => !Saved.Any(s => s.Name == c.Name)));
        }
    }

    private sealed class FakeDialog(RemoteConnection? result) : IConnectionDialog
    {
        public int ShowCount { get; private set; }

        public RemoteConnection? Show(IReadOnlyList<RemoteConnection> existing)
        {
            ShowCount++;
            return result;
        }
    }

    private sealed class FakeCatalog : IVolumeCatalog
    {
        public IEnumerable<VolumeLocation> List() =>
            [new VolumeLocation("pgdata", string.Empty, LinuxMountpoint: "/srv/docker/volumes/pgdata/_data")];
    }

    private sealed class FakeEndpoint : IFileEndpoint
    {
        public List<string> ListedDirectories { get; } = [];

        public List<string> DeletedFiles { get; } = [];

        public List<string> DeletedDirectories { get; } = [];

        public IEnumerable<ModelEntry> List(string absoluteDirectory)
        {
            ListedDirectories.Add(absoluteDirectory);
            return [new ModelFile("a.txt", 1)];
        }

        public System.IO.Stream OpenRead(string absolutePath) => new System.IO.MemoryStream("payload"u8.ToArray());

        public CopyResult WriteAll(string absolutePath, System.IO.Stream content, bool overwrite) => CopyResult.Success;

        public bool IsDirectory(string absolutePath) => false;

        public string Combine(string directory, string name) => directory.TrimEnd('/') + "/" + name;

        public void CreateDirectory(string absolutePath) { }

        public void DeleteFile(string absolutePath) => DeletedFiles.Add(absolutePath);

        public void DeleteDirectory(string absolutePath) => DeletedDirectories.Add(absolutePath);

        public CopyResult Rename(string source, string destination, bool overwrite) => CopyResult.Success;
    }

    private sealed class FakeExecutor : IDockerExecutor
    {
        public List<string> Copied { get; } = [];

        public IEnumerable<Container> EnumerateContainers() => [new Container("nginx")];

        public IEnumerable<ModelEntry> EnumerateContainer(DockerPathType path) => [];

        public void CreateFile(DockerPathType path) { }

        public void DeleteFile(DockerPathType path) { }

        public List<string> DeletedDirectories { get; } = [];

        public void DeleteDirectory(DockerPathType path) => DeletedDirectories.Add(path.LocalPath ?? string.Empty);

        public void CreateDirectory(DockerPathType path) { }

        public ExecuteResult Execute(DockerPathType path, string command) => ExecuteResult.Success;

        public CopyResult Copy(DockerPathType source, DockerPathType destination, bool overwrite, Direction direction)
        {
            Copied.Add(source.LocalPath ?? string.Empty);
            return CopyResult.Success;
        }

        public CopyResult Move(DockerPathType source, DockerPathType destination, bool overwrite, Direction direction) => CopyResult.Success;

        public CopyResult Rename(DockerPathType source, DockerPathType destination, bool overwrite) => CopyResult.Success;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using TotalCommander.DockerPlugin.Remote;
using TotalCommander.DockerPlugin.Resources;
using TotalCommander.DockerPlugin.Volumes;
using TotalCommander.Plugin.FileSystem.Interface;
using TotalCommander.Plugin.FileSystem.Interface.Extensions;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using TotalCommander.Plugin.FileSystem.Models;
using TotalCommander.Plugin.FileSystem.Native.Bridge.Models;
using TotalCommander.Plugin.Shared.Infrastructure.Logger;
using ModelDirectory = TotalCommander.Plugin.FileSystem.Models.Directory;
using ModelFile = TotalCommander.Plugin.FileSystem.Models.File;

namespace TotalCommander.DockerPlugin.Plugin;

// Top level of the plugin:
//   \                              -> this machine, "Connect to remote docker..." item, saved connections
//   \<machine>\...                 -> local node (DockerPlugin layout: containers, volumes)
//   \<connection>\...              -> remote node (RemoteNodePlugin layout)
//   \Connect to remote docker...   -> opens the connection dialog and saves the result
// Any failure of a node is logged and reported as "nothing", so Total Commander never sees an exception.
public sealed class DockerRoot : IFileSystemPlugin, IFileHub, IDirectoryHub, IExecutionHub, IMoveHub, IIconHub, ISymlinkHub
{
    public const string ConnectItemName = "Connect to remote docker...";

    private const char Separator = '\\';
    private const string Root = "\\";

    private enum NodeKind { None, Machine, Connect, Remote }

    // A path given by Total Commander: a plugin path (\node\...) or a Windows path.
    private readonly record struct Side(bool IsPlugin, string? Node, string Value);

    private readonly DockerPlugin _local;
    private readonly IConnectionStore _store;
    private readonly IConnectionDialog _dialog;
    private readonly Func<RemoteConnection, RemoteNodePlugin> _remoteFactory;
    private readonly string _machineName;
    private readonly IPluginHost _host;
    private readonly Dictionary<string, RemoteNodePlugin> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _nodeLock = new();
    private readonly ILogger _logger = new TraceLogger("docker-root.log");

    public DockerRoot()
        : this(NullPluginHost.Instance)
    {
    }

    public DockerRoot(IPluginHost host)
        : this(
            new DockerPlugin(),
            new ConnectionStore(ConnectionStore.DefaultPath),
            new WinConnectionDialog(),
            c => RemoteNodeFactory.Create(c, host),
            Environment.MachineName,
            host)
    {
    }

    public DockerRoot(
        DockerPlugin local,
        IConnectionStore store,
        IConnectionDialog dialog,
        Func<RemoteConnection, RemoteNodePlugin> remoteFactory,
        string machineName,
        IPluginHost? host = null)
    {
        _local = local;
        _store = store;
        _dialog = dialog;
        _remoteFactory = remoteFactory;
        _machineName = machineName;
        _host = host ?? NullPluginHost.Instance;
    }

    public string Name => "docker";

    public IEnumerable<Entry> EnumerateEntries(string path) =>
        Guard(() => EnumerateCore(path).ToList(), []);

    public void Init()
    {
        _local.Init();
    }

    public IntPtr ExtractIcon(string remoteName, bool small)
    {
        var (node, rest) = SplitNode(remoteName);
        if (node is null)
            return IconLoader.GetContainerIcon(active: true, small);

        return Guard(() => Classify(node) switch
        {
            NodeKind.Machine => _local.ExtractIcon(rest, small),
            NodeKind.Connect => IconLoader.GetContainerIcon(active: false, small),
            NodeKind.Remote => rest == Root
                ? IconLoader.GetContainerIcon(active: true, small)
                : NodeFor(ConnectionOf(node)).ExtractIcon(rest, small),
            _ => IntPtr.Zero,
        }, IntPtr.Zero);
    }

    public bool IsSymlink(string path) =>
        Guard(() =>
        {
            var (node, rest) = SplitNode(path);
            return node is not null && rest == Root && Classify(node) == NodeKind.Remote;
        }, false);

    void IFileHub.Create(string path) =>
        RouteVoid(path, (local, rest) => ((IFileHub)local).Create(rest), (node, rest) => node.CreateFile(rest));

    void IFileHub.Delete(string path)
    {
        var (node, rest) = SplitNode(path);
        if (node is not null && rest == Root)
        {
            if (Classify(node) == NodeKind.Remote)
                DeleteConnection(node);
            return;
        }

        RouteVoid(path, (local, r) => ((IFileHub)local).Delete(r), (n, r) => n.DeleteFile(r));
    }

    void IFileHub.Open(string path)
    {
        if (IsConnectItem(path))
        {
            OpenConnectionDialog();
            return;
        }

        RouteVoid(path, (local, rest) => ((IFileHub)local).Open(rest), (node, rest) => node.Open(rest));
    }

    void IDirectoryHub.Create(string path) =>
        RouteVoid(path, (local, rest) => ((IDirectoryHub)local).Create(rest), (node, rest) => node.CreateDirectory(rest));

    void IDirectoryHub.Delete(string path) =>
        RouteVoid(path, (local, rest) => ((IDirectoryHub)local).Delete(rest), (node, rest) => node.DeleteDirectory(rest));

    public ExecuteResult Execute(string path, string command) =>
        Route(path, ExecuteResult.Error, (local, rest) => local.Execute(rest, command), (node, rest) => node.Execute(rest, command));

    public CopyResult Copy(string source, string destination, bool overwrite, Direction direction) =>
        Transfer(source, destination, overwrite, move: false);

    public CopyResult Move(string source, string destination, bool overwrite, Direction direction) =>
        Transfer(source, destination, overwrite, move: true);

    public CopyResult Rename(string source, string destination, bool overwrite) =>
        Guard(() =>
        {
            var from = ToSide(source);
            var to = ToSide(destination);
            if (!from.IsPlugin || !to.IsPlugin || !SameNode(from.Node!, to.Node!))
                return CopyResult.Error;

            return Classify(from.Node!) switch
            {
                NodeKind.Machine => _local.Rename(from.Value, to.Value, overwrite),
                NodeKind.Remote => NodeFor(ConnectionOf(from.Node!)).Rename(from.Value, to.Value, overwrite),
                _ => CopyResult.Error,
            };
        }, CopyResult.Error);

    private IEnumerable<Entry> EnumerateCore(string path)
    {
        var (node, rest) = SplitNode(path);
        if (node is null)
            return RootEntries();

        return Classify(node) switch
        {
            NodeKind.Machine => _local.EnumerateEntries(rest),
            NodeKind.Remote => NodeFor(ConnectionOf(node)).EnumerateEntries(rest),
            _ => [],
        };
    }

    private IEnumerable<Entry> RootEntries()
    {
        var entries = new List<Entry>
        {
            new ModelDirectory(_machineName),
            new ModelFile(ConnectItemName, 0),
        };

        entries.AddRange(LoadConnections().Select(c => (Entry)new ModelFile(c.Name, 0)));

        return entries;
    }

    private void DeleteConnection(string name) =>
        Guard(() =>
        {
            var remaining = LoadConnections()
                .Where(c => !string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                .ToList();

            _store.Save(remaining);

            lock (_nodeLock)
            {
                _nodes.Remove(name);
            }
        });

    private void OpenConnectionDialog() =>
        Guard(() =>
        {
            var existing = LoadConnections();
            var connection = _dialog.Show(existing);
            if (connection is null)
                return;

            _store.Save([.. existing, connection]);

            lock (_nodeLock)
            {
                _nodes.Remove(connection.Name);
            }

            _host.RefreshPanel();
        });

    private IReadOnlyList<RemoteConnection> LoadConnections() =>
        Guard(() => _store.Load(), (IReadOnlyList<RemoteConnection>)[]);

    private RemoteNodePlugin NodeFor(RemoteConnection connection)
    {
        lock (_nodeLock)
        {
            if (!_nodes.TryGetValue(connection.Name, out var node))
            {
                node = _remoteFactory(connection);
                _nodes[connection.Name] = node;
            }

            return node;
        }
    }

    private void RouteVoid(string path, Action<DockerPlugin, string> onLocal, Action<RemoteNodePlugin, string> onRemote) =>
        Route(
            path,
            0,
            (local, rest) => { onLocal(local, rest); return 0; },
            (node, rest) => { onRemote(node, rest); return 0; });

    private T Route<T>(string path, T fallback, Func<DockerPlugin, string, T> onLocal, Func<RemoteNodePlugin, string, T> onRemote)
    {
        var (node, rest) = SplitNode(path);
        if (node is null)
            return fallback;

        return Guard(() => Classify(node) switch
        {
            NodeKind.Machine => onLocal(_local, rest),
            NodeKind.Remote => onRemote(NodeFor(ConnectionOf(node)), rest),
            _ => fallback,
        }, fallback);
    }

    // Copy and Move. When every plugin side is on this machine, the local node does the work as before.
    // Otherwise both sides become file endpoints and VolumeCopier copies them: remote volumes, remote
    // containers and transfers between nodes all go this way.
    private CopyResult Transfer(string source, string destination, bool overwrite, bool move) =>
        Guard(() =>
        {
            var from = ToSide(source);
            var to = ToSide(destination);

            var pluginSides = new[] { from, to }.Where(s => s.IsPlugin).ToList();
            if (pluginSides.Count == 0)
                return CopyResult.Error;

            if (pluginSides.All(s => Classify(s.Node!) == NodeKind.Machine))
            {
                return move
                    ? _local.Move(from.Value, to.Value, overwrite, DirectionOf(from, to))
                    : _local.Copy(from.Value, to.Value, overwrite, DirectionOf(from, to));
            }

            var fromFile = ResolveSide(from, forWrite: false);
            var toFile = ResolveSide(to, forWrite: true);
            if (fromFile is null || toFile is null)
                return CopyResult.Error;

            return VolumeCopier.Copy(
                fromFile.Endpoint,
                fromFile.Absolute,
                toFile.Endpoint,
                toFile.Absolute,
                overwrite,
                removeSource: move && !fromFile.IsVolume && !IsRemoteSide(from));
        }, CopyResult.Error);

    // Remote files are never removed by a move: the source stays, like a volume source.
    private bool IsRemoteSide(Side side) =>
        side.IsPlugin && Classify(side.Node!) == NodeKind.Remote;
    private FileSide? ResolveSide(Side side, bool forWrite)
    {
        if (!side.IsPlugin)
            return new FileSide(new LocalVolumeEndpoint(new VolumeFileSystem()), side.Value, IsVolume: false);

        return Classify(side.Node!) switch
        {
            NodeKind.Machine => _local.ResolveFileSide(side.Value, forWrite),
            NodeKind.Remote => NodeFor(ConnectionOf(side.Node!)).ResolveFileSide(side.Value, forWrite),
            _ => null,
        };
    }

    // Local DockerPlugin copies need its Direction: a plugin source means Out, a plugin destination means In.
    private static Direction DirectionOf(Side from, Side to)
    {
        if (from.IsPlugin && to.IsPlugin)
            return Direction.Inter;

        return from.IsPlugin ? Direction.Out : Direction.In;
    }

    private static bool SameNode(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private NodeKind Classify(string node)
    {
        if (string.Equals(node, _machineName, StringComparison.OrdinalIgnoreCase))
            return NodeKind.Machine;

        if (string.Equals(node, ConnectItemName, StringComparison.OrdinalIgnoreCase))
            return NodeKind.Connect;

        return LoadConnections().Any(c => string.Equals(c.Name, node, StringComparison.OrdinalIgnoreCase))
            ? NodeKind.Remote
            : NodeKind.None;
    }

    // Connection for a node that Classify() reported as remote.
    private RemoteConnection ConnectionOf(string node) =>
        LoadConnections().First(c => string.Equals(c.Name, node, StringComparison.OrdinalIgnoreCase));

    private bool IsConnectItem(string path) =>
        string.Equals(SplitNode(path).Node, ConnectItemName, StringComparison.OrdinalIgnoreCase);

    private static Side ToSide(string path)
    {
        if (!IsPluginPath(path))
            return new Side(IsPlugin: false, Node: null, Value: path);

        var (node, remainder) = SplitNode(path);
        return new Side(IsPlugin: true, Node: node, Value: remainder);
    }

    private static bool IsPluginPath(string path) =>
        path.Length > 0 && path[0] == Separator && !(path.Length > 1 && path[1] == Separator);

    private static (string? Node, string Remainder) SplitNode(string path)
    {
        var parts = path.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return (null, Root);

        var rest = parts.Length > 1
            ? Separator.ToString() + string.Join(Separator, parts.Skip(1))
            : Root;

        return (parts[0], rest);
    }

    // Plugin errors must not escape into Total Commander: log, then report "nothing".
    private T Guard<T>(Func<T> action, T fallback)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, $"docker plugin: {ex.GetType().Name}: {ex.Message}");
            return fallback;
        }
    }

    private void Guard(Action action) =>
        Guard(() => { action(); return 0; }, 0);
}

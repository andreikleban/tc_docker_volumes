using System;
using System.Collections.Generic;
using System.Linq;
using TotalCommander.DockerPlugin.Remote;
using TotalCommander.DockerPlugin.Resources;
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
public sealed class DockerRoot : IFileSystemPlugin, IFileHub, IDirectoryHub, IExecutionHub, IMoveHub, IIconHub
{
    public const string ConnectItemName = "Connect to remote docker...";

    private const char Separator = '\\';
    private const string Root = "\\";

    private enum NodeKind { None, Machine, Connect, Remote }

    private readonly DockerPlugin _local;
    private readonly IConnectionStore _store;
    private readonly IConnectionDialog _dialog;
    private readonly Func<RemoteConnection, RemoteNodePlugin> _remoteFactory;
    private readonly string _machineName;
    private readonly Dictionary<string, RemoteNodePlugin> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _nodeLock = new();
    private readonly ILogger _logger = new TraceLogger("docker-root.log");

    public DockerRoot()
        : this(new DockerPlugin(), new ConnectionStore(ConnectionStore.DefaultPath), new WinConnectionDialog(), RemoteNodeFactory.Create, Environment.MachineName)
    {
    }

    public DockerRoot(
        DockerPlugin local,
        IConnectionStore store,
        IConnectionDialog dialog,
        Func<RemoteConnection, RemoteNodePlugin> remoteFactory,
        string machineName)
    {
        _local = local;
        _store = store;
        _dialog = dialog;
        _remoteFactory = remoteFactory;
        _machineName = machineName;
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

    void IFileHub.Create(string path) =>
        RouteVoid(path, (local, rest) => ((IFileHub)local).Create(rest), (node, rest) => node.CreateFile(rest));

    void IFileHub.Delete(string path) =>
        RouteVoid(path, (local, rest) => ((IFileHub)local).Delete(rest), (node, rest) => node.DeleteFile(rest));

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
        Transfer(
            source,
            destination,
            direction,
            (local, s, d) => local.Copy(s, d, overwrite, direction),
            (_, _, _) => CopyResult.Error); // Remote copy: implemented with the transfer step of the remote node.

    public CopyResult Move(string source, string destination, bool overwrite, Direction direction) =>
        Transfer(
            source,
            destination,
            direction,
            (local, s, d) => local.Move(s, d, overwrite, direction),
            (_, _, _) => CopyResult.Error);

    public CopyResult Rename(string source, string destination, bool overwrite) =>
        Transfer(
            source,
            destination,
            Direction.Inter,
            (local, s, d) => local.Rename(s, d, overwrite),
            (node, s, d) => node.Rename(s, d, overwrite));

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

        entries.AddRange(LoadConnections().Select(c => (Entry)new ModelDirectory(c.Name)));

        return entries;
    }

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

        return Guard(() => node is null
            ? fallback
            : Classify(node) switch
            {
                NodeKind.Machine => onLocal(_local, rest),
                NodeKind.Remote => onRemote(NodeFor(ConnectionOf(node)), rest),
                _ => fallback,
            }, fallback);
    }

    // Copy, Move and Rename: a plugin side (\...) must belong to one node; the Windows side is passed as is.
    private CopyResult Transfer(
        string source,
        string destination,
        Direction direction,
        Func<DockerPlugin, string, string, CopyResult> onLocal,
        Func<RemoteNodePlugin, string, string, CopyResult> onRemote)
    {
        var sourceIsPlugin = IsPluginPath(source);
        var destinationIsPlugin = IsPluginPath(destination);

        return Guard(() =>
        {
            var sourceNode = sourceIsPlugin ? SplitNode(source).Node : null;
            var destinationNode = destinationIsPlugin ? SplitNode(destination).Node : null;

            var node = sourceNode ?? destinationNode;
            if (node is null)
                return CopyResult.Error;

            if (sourceNode is not null && destinationNode is not null
                && !SameNode(sourceNode, destinationNode))
                return CopyResult.Error;

            var sourceRest = sourceIsPlugin ? SplitNode(source).Remainder : source;
            var destinationRest = destinationIsPlugin ? SplitNode(destination).Remainder : destination;

            return Classify(node) switch
            {
                NodeKind.Machine => onLocal(_local, sourceRest, destinationRest),
                NodeKind.Remote => onRemote(NodeFor(ConnectionOf(node)), sourceRest, destinationRest),
                _ => CopyResult.Error,
            };
        }, CopyResult.Error);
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

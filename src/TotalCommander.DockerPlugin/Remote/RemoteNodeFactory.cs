using System;
using TotalCommander.DockerPlugin.Commander.Docker;
using TotalCommander.DockerPlugin.Docker;
using TotalCommander.DockerPlugin.Plugin;
using TotalCommander.DockerPlugin.Volumes;

namespace TotalCommander.DockerPlugin.Remote;

// Builds a remote node from a saved connection. One SSH session is shared by containers and volumes.
public static class RemoteNodeFactory
{
    public static RemoteNodePlugin Create(RemoteConnection connection) =>
        Create(connection, NullPluginHost.Instance);

    public static RemoteNodePlugin Create(RemoteConnection connection, IPluginHost host)
    {
        var label = $"Connecting to {connection.Name} ({connection.Host})...";
        host.ReportProgress(label, "SSH handshake", 10);
        try
        {
            var session = new SshSession(() => SshProcessTransport.Start(connection), TimeSpan.FromSeconds(30));
            host.ReportProgress(label, "Checking Docker...", 60);
            var cli = new RemoteDockerCli(session);

            // Without the Docker root the volume catalog would fall back to local Windows paths,
            // so a node without a readable root must not be created at all.
            var root = DockerRootDir.Resolve(cli)
                ?? throw new RemoteUnavailableException($"cannot read the Docker root on {connection.Host} (see remote.log)");

            return new RemoteNodePlugin(
                new DockerExecutor(cli),
                new DockerVolumeCatalog(cli, root),
                location => new RemoteVolumeEndpoint(
                    session,
                    location.LinuxMountpoint ?? throw new RemoteVolumeException($"volume '{location.Name}' has no mountpoint")),
                name => new ContainerFileEndpoint(session, name),
                new RemoteJournalConsole(connection));
        }
        finally
        {
            host.ReportProgress(string.Empty, string.Empty, 100);
        }
    }
}

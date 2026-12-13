using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TotalCommander.DockerPlugin.Docker;
using TotalCommander.DockerPlugin.Volumes;

namespace TotalCommander.DockerPlugin.Remote;

// Asks the user for a new SSH connection. Returns null when the user cancels.
public interface IConnectionDialog
{
    RemoteConnection? Show(IReadOnlyList<RemoteConnection> existing);
}

// Production dialog: the Win32 form from ConnectionDialog, owned by the foreground window (Total Commander).
public sealed class WinConnectionDialog : IConnectionDialog
{
    public RemoteConnection? Show(IReadOnlyList<RemoteConnection> existing) =>
        ConnectionDialog.Show(GetForegroundWindow(), existing, null, Test);

    // "Test" button: connects over SSH and asks docker for its root directory.
    private static string Test(RemoteConnection connection)
    {
        try
        {
            using var session = new SshSession(() => SshProcessTransport.Start(connection), TimeSpan.FromSeconds(15));
            var root = DockerRootDir.Resolve(new RemoteDockerCli(session));

            return root is null
                ? "Docker is not reachable on this host (see remote.log)."
                : "OK: Docker root " + root;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}

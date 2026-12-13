using System.Diagnostics;
using TotalCommander.DockerPlugin.Remote;

namespace TotalCommander.DockerPlugin.Plugin;

// Opens the container log (docker logs -f) in its own console window.
// The window is kept open after the log stops, so the last lines stay readable.
public interface IJournalConsole
{
    void Open(string container);
}

public sealed class NullJournalConsole : IJournalConsole
{
    public void Open(string container) { }
}

public sealed class LocalJournalConsole : IJournalConsole
{
    private const int TailLines = 200;

    public void Open(string container)
    {
        if (!ContainerLayout.IsValidName(container))
            return;

        Process.Start(StartInfo(container))?.Dispose();
    }

    public static ProcessStartInfo StartInfo(string container) => new("cmd.exe")
    {
        Arguments = $"/k docker logs -f --tail {TailLines} {container}",
        UseShellExecute = false,
    };
}

public sealed class RemoteJournalConsole(RemoteConnection connection) : IJournalConsole
{
    private const int TailLines = 200;

    public void Open(string container)
    {
        if (!ContainerLayout.IsValidName(container))
            return;

        Process.Start(StartInfo(connection, container))?.Dispose();
    }

    // The remote command is quoted for the remote shell; the whole ssh line runs in cmd.exe.
    public static ProcessStartInfo StartInfo(RemoteConnection connection, string container)
    {
        var remoteCommand = PosixQuote.Join(["docker", "logs", "-f", "--tail", TailLines.ToString(), container]);

        return new("cmd.exe")
        {
            Arguments = $"/k ssh.exe {SshArguments.BuildInteractive(connection, remoteCommand)}",
            UseShellExecute = false,
        };
    }
}

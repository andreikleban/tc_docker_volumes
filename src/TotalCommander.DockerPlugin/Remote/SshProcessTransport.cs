using System;
using System.Diagnostics;
using System.IO;

namespace TotalCommander.DockerPlugin.Remote;

// Runs the Windows OpenSSH client. Raw BaseStreams keep stdout binary-safe for file transfers.
public sealed class SshProcessTransport : ISshTransport
{
    private readonly Process _process;

    private SshProcessTransport(Process process)
    {
        _process = process;
    }

    public static SshProcessTransport Start(RemoteConnection connection)
    {
        var startInfo = new ProcessStartInfo("ssh.exe", SshArguments.Build(connection))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        var process = Process.Start(startInfo)
            ?? throw new RemoteUnavailableException("cannot start ssh.exe");

        return new SshProcessTransport(process);
    }

    public Stream StdIn => _process.StandardInput.BaseStream;

    public Stream StdOut => _process.StandardOutput.BaseStream;

    public Stream StdErr => _process.StandardError.BaseStream;

    public bool HasExited => _process.HasExited;

    public void Dispose()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited between the check and the kill.
        }

        _process.Dispose();
    }
}

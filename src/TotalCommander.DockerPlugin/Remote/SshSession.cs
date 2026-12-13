using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace TotalCommander.DockerPlugin.Remote;

public sealed record SshResult(int ExitCode, byte[] Stdout, string Stderr);

public interface ISshTransport : IDisposable
{
    Stream StdIn { get; }

    Stream StdOut { get; }

    Stream StdErr { get; }

    bool HasExited { get; }
}

public interface ISshSession : IDisposable
{
    // Throws RemoteUnavailableException when the connection is lost or does not answer in time.
    SshResult Execute(string command, byte[]? stdin = null);
}

public sealed class RemoteUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

// One long-lived ssh process per connection. Commands go to the remote `sh` through stdin; each command is
// followed by a unique marker on stdout (with exit code) and on stderr, which delimits its output.
// Windows OpenSSH does not support ControlMaster, so this is the only way to avoid a reconnect per operation.
public sealed class SshSession : ISshSession
{
    private readonly Func<ISshTransport> _open;
    private readonly TimeSpan _timeout;
    private readonly Func<string> _newMarker;
    private readonly object _gate = new();
    private ISshTransport? _transport;

    public SshSession(Func<ISshTransport> open, TimeSpan commandTimeout, Func<string>? newMarker = null)
    {
        _open = open;
        _timeout = commandTimeout;
        _newMarker = newMarker ?? (() => Guid.NewGuid().ToString("N"));
    }

    public SshResult Execute(string command, byte[]? stdin = null)
    {
        lock (_gate)
        {
            try
            {
                var transport = EnsureTransport();
                var marker = _newMarker();
                return Run(transport, BuildLine(command, stdin, marker), marker);
            }
            catch (RemoteUnavailableException)
            {
                DropTransport();
                throw;
            }
            catch (IOException ex)
            {
                DropTransport();
                throw new RemoteUnavailableException("ssh connection lost", ex);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            DropTransport();
        }
    }

    private ISshTransport EnsureTransport()
    {
        if (_transport is { HasExited: false })
            return _transport;

        DropTransport();

        ISshTransport transport;
        try
        {
            transport = _open();
        }
        catch (Exception ex) when (ex is not RemoteUnavailableException)
        {
            throw new RemoteUnavailableException("cannot start ssh", ex);
        }

        // Handshake: drains banners and MOTD that ssh prints before the first command.
        try
        {
            var marker = _newMarker();
            Run(transport, BuildLine("true", null, marker), marker);
        }
        catch
        {
            transport.Dispose();
            throw;
        }

        _transport = transport;
        return transport;
    }

    private void DropTransport()
    {
        _transport?.Dispose();
        _transport = null;
    }

    private SshResult Run(ISshTransport transport, string line, string marker)
    {
        var stdoutEnd = Encoding.ASCII.GetBytes("\n" + marker + ":");
        var stderrEnd = Encoding.ASCII.GetBytes("\n" + marker + "\n");

        var stdoutTask = Task.Run(() => ReadUntilSuffix(transport.StdOut, stdoutEnd, readExitCode: true));
        var stderrTask = Task.Run(() => ReadUntilSuffix(transport.StdErr, stderrEnd, readExitCode: false));

        var bytes = Encoding.UTF8.GetBytes(line);
        transport.StdIn.Write(bytes, 0, bytes.Length);
        transport.StdIn.Flush();

        if (!Task.WaitAll([stdoutTask, stderrTask], _timeout))
            throw new RemoteUnavailableException($"remote command timeout after {_timeout.TotalMilliseconds:0} ms");

        var stdout = stdoutTask.Result;
        var stderr = stderrTask.Result;
        if (stdout is null || stderr is null)
            throw new RemoteUnavailableException("ssh session ended before the command completed");

        return new SshResult(stdout.ExitCode, stdout.Body, Encoding.UTF8.GetString(stderr.Body));
    }

    private static string BuildLine(string command, byte[]? stdin, string marker)
    {
        var run = stdin is null
            ? $"({command}) </dev/null"
            : $"printf '%s' '{Convert.ToBase64String(stdin)}' | base64 -d | ({command})";

        return $"{run}; __rc=$?; printf '\\n%s:%s\\n' '{marker}' \"$__rc\"; printf '\\n%s\\n' '{marker}' >&2\n";
    }

    private static ReadOutcome? ReadUntilSuffix(Stream stream, byte[] suffix, bool readExitCode)
    {
        using var buffer = new MemoryStream();

        int next;
        while ((next = stream.ReadByte()) >= 0)
        {
            buffer.WriteByte((byte)next);
            if (!EndsWith(buffer, suffix))
                continue;

            var body = buffer.GetBuffer().AsSpan(0, (int)buffer.Length - suffix.Length).ToArray();
            if (!readExitCode)
                return new ReadOutcome(body, 0);

            var digits = new StringBuilder();
            while ((next = stream.ReadByte()) >= 0 && next != '\n')
                digits.Append((char)next);

            if (next < 0 || !int.TryParse(digits.ToString(), out var exitCode))
                return null;

            return new ReadOutcome(body, exitCode);
        }

        return null;
    }

    private static bool EndsWith(MemoryStream buffer, byte[] suffix) =>
        buffer.Length >= suffix.Length
        && buffer.GetBuffer().AsSpan((int)buffer.Length - suffix.Length, suffix.Length).SequenceEqual(suffix);

    private sealed record ReadOutcome(byte[] Body, int ExitCode);
}

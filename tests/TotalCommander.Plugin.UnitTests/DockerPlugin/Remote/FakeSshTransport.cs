using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TotalCommander.DockerPlugin.Remote;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

// Test double for an ssh process. Each command line written to StdIn is answered by `responder`,
// which returns the stdout body, exit code and stderr text. Returning null simulates a hung remote.
internal sealed class FakeSshTransport : ISshTransport
{
    private static readonly Regex MarkerPattern = new(@"printf '\\n%s:%s\\n' '([^']+)'", RegexOptions.Compiled);

    private readonly ByteQueueStream _stdout = new();
    private readonly ByteQueueStream _stderr = new();
    private readonly Func<string, (byte[] Stdout, int ExitCode, string Stderr)?>? _responder;

    public FakeSshTransport(Func<string, (byte[] Stdout, int ExitCode, string Stderr)?>? responder = null)
    {
        _responder = responder;
        StdIn = new LineStream(OnLine);
    }

    public Stream StdIn { get; }

    public Stream StdOut => _stdout;

    public Stream StdErr => _stderr;

    public bool HasExited { get; private set; }

    public static FakeSshTransport ExitsImmediately()
    {
        var transport = new FakeSshTransport();
        transport._stdout.EndOfData();
        transport._stderr.EndOfData();
        transport.HasExited = true;
        return transport;
    }

    public void Dispose()
    {
        _stdout.EndOfData();
        _stderr.EndOfData();
    }

    private void OnLine(string line)
    {
        if (_responder is null)
            return;

        var marker = MarkerPattern.Match(line).Groups[1].Value;
        var reply = _responder(line);
        if (reply is null)
            return;

        var (stdout, exitCode, stderr) = reply.Value;
        var prefix = Encoding.ASCII.GetBytes($"\n{marker}:{exitCode}\n");
        var outBytes = new byte[stdout.Length + prefix.Length];
        Array.Copy(stdout, outBytes, stdout.Length);
        Array.Copy(prefix, 0, outBytes, stdout.Length, prefix.Length);
        _stdout.Enqueue(outBytes);

        var errBytes = Encoding.UTF8.GetBytes(stderr + $"\n{marker}\n");
        _stderr.Enqueue(errBytes);
    }

    private sealed class LineStream(Action<string> onLine) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            onLine(Encoding.UTF8.GetString(buffer, offset, count));
        }
    }

    private sealed class ByteQueueStream : Stream
    {
        private readonly BlockingCollection<byte> _bytes = new(new ConcurrentQueue<byte>());

        public void Enqueue(ReadOnlySpan<byte> data)
        {
            foreach (var b in data)
                _bytes.Add(b);
        }

        public void EndOfData() => _bytes.CompleteAdding();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0)
                return 0;

            if (!_bytes.TryTake(out var first, Timeout.Infinite))
                return 0;

            buffer[offset] = first;
            var n = 1;
            while (n < count && _bytes.TryTake(out var b, 0))
                buffer[offset + n++] = b;

            return n;
        }
    }
}

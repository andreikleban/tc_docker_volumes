using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TotalCommander.DockerPlugin.Remote;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using Entry = TotalCommander.Plugin.FileSystem.Models.Entry;
using ModelDirectory = TotalCommander.Plugin.FileSystem.Models.Directory;
using ModelFile = TotalCommander.Plugin.FileSystem.Models.File;

namespace TotalCommander.DockerPlugin.Volumes;

public sealed class RemoteVolumeException(string message) : Exception(message);

// Volume files on a remote host. Every command runs as `sudo -n` (the SSH user is not root; /srv/docker is root-only).
// Content is sent through stdin and read from stdout as raw bytes, so no base64 is needed on the Linux side.
public sealed class RemoteVolumeEndpoint(ISshSession session, string absoluteRoot) : IFileEndpoint
{
    private const int ChunkSize = 256 * 1024;

    private const long MaxReadBytes = 100L * 1024 * 1024;

    private readonly string _root = absoluteRoot.TrimEnd('/');

    public IEnumerable<Entry> List(string absoluteDirectory)
    {
        var output = Sudo("find", Resolve(absoluteDirectory), "-mindepth", "1", "-maxdepth", "1", "-printf", "%y\\t%s\\t%f\\0");

        return output
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(record => record.Split('\t', 3))
            .Where(parts => parts.Length == 3)
            .Select(parts => parts[0] == "d"
                ? (Entry)new ModelDirectory(parts[2])
                : new ModelFile(parts[2], ulong.TryParse(parts[1], out var size) ? size : 0));
    }

    // Reads the whole file into memory. Larger files are refused instead of exhausting memory.
    public Stream OpenRead(string absolutePath)
    {
        var result = Run("cat", Resolve(absolutePath));
        if (result.Stdout.LongLength > MaxReadBytes)
            throw new RemoteVolumeException($"file is larger than {MaxReadBytes / (1024 * 1024)} MiB");

        return new MemoryStream(result.Stdout, writable: false);
    }

    public CopyResult WriteAll(string absolutePath, Stream content, bool overwrite)
    {
        var target = Resolve(absolutePath);
        if (!overwrite && Exists(target))
            return CopyResult.Exists;

        // Written to a temporary name and moved into place only after every chunk arrived.
        var temp = target + ".tc-tmp";
        try
        {
            var buffer = new byte[ChunkSize];
            var first = true;
            int read;
            while ((read = ReadFull(content, buffer)) > 0)
            {
                var redirect = first ? ">" : ">>";
                SudoWithStdin(buffer[..read], "sh", "-c", $"cat {redirect} \"$1\"", "sh", temp);
                first = false;
            }

            if (first)
                Sudo("sh", "-c", ": > \"$1\"", "sh", temp);

            Sudo("mv", overwrite ? "-f" : "-n", temp, target);
            return CopyResult.Success;
        }
        catch (Exception ex) when (ex is RemoteVolumeException or RemoteUnavailableException)
        {
            TryRemoveTemp(temp);
            throw;
        }
    }

    public bool IsDirectory(string absolutePath) =>
        session.Execute("sudo -n " + PosixQuote.Join(["test", "-d", Resolve(absolutePath)])).ExitCode == 0;

    public string Combine(string directory, string name) => directory.TrimEnd('/') + "/" + name;

    public void CreateDirectory(string absolutePath) => Sudo("mkdir", "--", Resolve(absolutePath));

    public void DeleteFile(string absolutePath) => Sudo("rm", "--", Resolve(absolutePath));

    // Non-recursive: rmdir fails on a non-empty directory, so no data is removed by accident.
    public void DeleteDirectory(string absolutePath) => Sudo("rmdir", "--", Resolve(absolutePath));

    // Rename never overwrites: an existing destination is reported, not replaced.
    public CopyResult Rename(string source, string destination, bool overwrite)
    {
        var to = Resolve(destination);
        if (Exists(to))
            return CopyResult.Exists;

        Sudo("mv", "-n", "--", Resolve(source), to);
        return CopyResult.Success;
    }

    private string Resolve(string absolutePath)
    {
        var normalized = absolutePath.Replace('\\', '/');

        if (normalized.Split('/').Any(part => part == ".."))
            throw new ArgumentException("parent directory segments are not allowed", nameof(absolutePath));

        if (normalized != _root && !normalized.StartsWith(_root + "/", StringComparison.Ordinal))
            throw new ArgumentException("path is outside the volume", nameof(absolutePath));

        return normalized;
    }

    private bool Exists(string absolutePath)
    {
        var result = session.Execute("sudo -n " + PosixQuote.Join(["test", "-e", absolutePath]));
        if (result.ExitCode == 0)
            return true;

        ThrowIfSudoNeedsPassword(result);
        return false;
    }

    private string Sudo(params string[] args) => Encoding.UTF8.GetString(Run(args).Stdout);

    private void SudoWithStdin(byte[] stdin, params string[] args)
    {
        var result = session.Execute("sudo -n " + PosixQuote.Join(args), stdin);
        Check(result);
    }

    private SshResult Run(params string[] args)
    {
        var result = session.Execute("sudo -n " + PosixQuote.Join(args));
        Check(result);
        return result;
    }

    private static void Check(SshResult result)
    {
        if (result.ExitCode == 0)
            return;

        ThrowIfSudoNeedsPassword(result);
        throw new RemoteVolumeException($"remote command failed (exit {result.ExitCode}): {result.Stderr.Trim()}");
    }

    private static void ThrowIfSudoNeedsPassword(SshResult result)
    {
        if (result.Stderr.Contains("password is required", StringComparison.OrdinalIgnoreCase))
            throw new RemoteVolumeException(
                "sudo needs a password on the remote host: configure NOPASSWD for the Docker user (see the design document)");
    }

    private void TryRemoveTemp(string temp)
    {
        try
        {
            session.Execute("sudo -n " + PosixQuote.Join(["rm", "-f", "--", temp]));
        }
        catch (Exception ex) when (ex is RemoteVolumeException or RemoteUnavailableException)
        {
            // Best effort: the session may be gone, and the temporary name is never a volume entry the user opens.
        }
    }

    private static int ReadFull(Stream stream, byte[] buffer)
    {
        var total = 0;
        int read;
        while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
            total += read;

        return total;
    }
}

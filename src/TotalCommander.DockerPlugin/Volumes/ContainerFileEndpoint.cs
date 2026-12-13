using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using TotalCommander.DockerPlugin.Remote;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using Entry = TotalCommander.Plugin.FileSystem.Models.Entry;
using ModelDirectory = TotalCommander.Plugin.FileSystem.Models.Directory;
using ModelFile = TotalCommander.Plugin.FileSystem.Models.File;

namespace TotalCommander.DockerPlugin.Volumes;

// Files inside a container on a remote host. Every operation is `docker exec -i <container> ...` through the SSH session.
// Content goes through stdin/stdout as raw bytes. Files larger than MaxBytes are refused in both directions.
public sealed class ContainerFileEndpoint(ISshSession session, string container) : IFileEndpoint
{
    private const long MaxBytes = 10L * 1024 * 1024;

    public IEnumerable<Entry> List(string absoluteDirectory)
    {
        var output = Encoding.UTF8.GetString(Run(null, "find", absoluteDirectory, "-mindepth", "1", "-maxdepth", "1", "-exec", "stat", "-c", "%A %s %n", "--", "{}", "+"));

        return output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', 3))
            .Where(parts => parts.Length == 3)
            .Select(parts => parts[0].StartsWith('d')
                ? (Entry)new ModelDirectory(BaseName(parts[2]))
                : new ModelFile(BaseName(parts[2]), ulong.TryParse(parts[1], out var size) ? size : 0));
    }

    public Stream OpenRead(string absolutePath)
    {
        // One byte over the limit is requested, so an oversized file is detected without reading all of it.
        var bytes = Run(null, "head", "-c", (MaxBytes + 1).ToString(CultureInfo.InvariantCulture), absolutePath);
        if (bytes.LongLength > MaxBytes)
            throw new RemoteVolumeException($"file is larger than {MaxBytes / (1024 * 1024)} MiB");

        return new MemoryStream(bytes, writable: false);
    }

    public CopyResult WriteAll(string absolutePath, Stream content, bool overwrite)
    {
        if (!overwrite && Exists(absolutePath))
            return CopyResult.Exists;

        var bytes = ReadLimited(content);

        // Written next to the target and moved into place; a failed write removes the temporary file.
        Run(
            bytes,
            "sh", "-c", "cat > \"$1.tc-tmp\" && mv -f -- \"$1.tc-tmp\" \"$1\" || { rm -f -- \"$1.tc-tmp\"; exit 1; }",
            "sh",
            absolutePath);

        return CopyResult.Success;
    }

    public bool IsDirectory(string absolutePath) =>
        session.Execute(Docker("test", "-d", absolutePath)).ExitCode == 0;

    public string Combine(string directory, string name) => directory.TrimEnd('/') + "/" + name;

    public void CreateDirectory(string absolutePath) => Run(null, "mkdir", "--", absolutePath);

    public void DeleteFile(string absolutePath) => Run(null, "rm", "--", absolutePath);

    // Non-recursive: rmdir fails on a non-empty directory.
    public void DeleteDirectory(string absolutePath) => Run(null, "rmdir", "--", absolutePath);

    // Rename never overwrites: an existing destination is reported, not replaced.
    public CopyResult Rename(string source, string destination, bool overwrite)
    {
        if (!overwrite && Exists(destination))
            return CopyResult.Exists;

        Run(null, "mv", overwrite ? "-f" : "-n", "--", source, destination);
        return CopyResult.Success;
    }

    private bool Exists(string absolutePath) =>
        session.Execute(Docker("sh", "-c", "[ -e \"$1\" ]", "sh", absolutePath)).ExitCode == 0;

    private byte[] Run(byte[]? stdin, params string[] args)
    {
        var result = session.Execute(Docker(args), stdin);
        if (result.ExitCode != 0)
            throw new RemoteVolumeException($"docker exec failed in '{container}' (exit {result.ExitCode}): {result.Stderr.Trim()}");

        return result.Stdout;
    }

    private string Docker(params string[] args) =>
        PosixQuote.Join(["docker", "exec", "-i", container, .. args]);

    private static byte[] ReadLimited(Stream content)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = content.Read(chunk, 0, chunk.Length)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBytes)
                throw new RemoteVolumeException($"file is larger than {MaxBytes / (1024 * 1024)} MiB");
        }

        return buffer.ToArray();
    }

    private static string BaseName(string path) => path[(path.LastIndexOf('/') + 1)..];
}

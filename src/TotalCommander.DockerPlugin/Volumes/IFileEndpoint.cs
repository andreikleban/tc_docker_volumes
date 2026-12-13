using System.Collections.Generic;
using System.IO;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using Entry = TotalCommander.Plugin.FileSystem.Models.Entry;

namespace TotalCommander.DockerPlugin.Volumes;

// File operations inside one volume. Paths are absolute paths on the machine that holds the volume.
// Deletes are never recursive. Local and remote volumes share this contract.
public interface IFileEndpoint
{
    IEnumerable<Entry> List(string absoluteDirectory);

    Stream OpenRead(string absolutePath);

    CopyResult WriteAll(string absolutePath, Stream content, bool overwrite);

    bool IsDirectory(string absolutePath);

    // Joins a directory path and an entry name with this endpoint's separator ('\' locally, '/' on Linux).
    string Combine(string directory, string name);

    void CreateDirectory(string absolutePath);

    void DeleteFile(string absolutePath);

    void DeleteDirectory(string absolutePath);

    CopyResult Rename(string source, string destination, bool overwrite);
}

// One side of a copy: the endpoint that owns the file, its absolute path there, and whether it is a volume
// (a volume is never removed by a move, see VolumeCopier).
public sealed record FileSide(IFileEndpoint Endpoint, string Absolute, bool IsVolume);

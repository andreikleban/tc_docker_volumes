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

    void CreateDirectory(string absolutePath);

    void DeleteFile(string absolutePath);

    void DeleteDirectory(string absolutePath);

    CopyResult Rename(string source, string destination, bool overwrite);
}

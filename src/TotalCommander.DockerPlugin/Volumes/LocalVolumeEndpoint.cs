using System;
using System.Collections.Generic;
using System.IO;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using Entry = TotalCommander.Plugin.FileSystem.Models.Entry;

namespace TotalCommander.DockerPlugin.Volumes;

public sealed class LocalVolumeEndpoint(VolumeFileSystem files) : IFileEndpoint
{
    public IEnumerable<Entry> List(string absoluteDirectory) => files.Enumerate(absoluteDirectory);

    public Stream OpenRead(string absolutePath) => File.OpenRead(absolutePath);

    public bool IsDirectory(string absolutePath) => Directory.Exists(absolutePath);

    public string Combine(string directory, string name) => Path.Combine(directory, name);

    public CopyResult WriteAll(string absolutePath, Stream content, bool overwrite)
    {
        if (!overwrite && (File.Exists(absolutePath) || Directory.Exists(absolutePath)))
            return CopyResult.Exists;

        // Write to a temporary file first: a failed transfer never leaves a partial target.
        var temp = absolutePath + ".tc-tmp";
        try
        {
            using (var file = File.Create(temp))
                content.CopyTo(file);

            File.Move(temp, absolutePath, overwrite);
            return CopyResult.Success;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            return CopyResult.Error;
        }
    }

    public void CreateDirectory(string absolutePath) => files.CreateDirectory(absolutePath);

    public void DeleteFile(string absolutePath) => files.DeleteFile(absolutePath);

    public void DeleteDirectory(string absolutePath) => files.DeleteDirectory(absolutePath);

    public CopyResult Rename(string source, string destination, bool overwrite) =>
        files.Rename(source, destination, overwrite);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the temporary file is named so it is never mistaken for a volume entry.
        }
    }
}

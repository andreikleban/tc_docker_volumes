using System.IO;
using System.Linq;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using ModelDirectory = TotalCommander.Plugin.FileSystem.Models.Directory;

namespace TotalCommander.DockerPlugin.Volumes;

// Copies a file or a directory tree between two file endpoints (local folder, volume, container).
// Files are streamed from the source to the destination; directories are walked through List.
public static class VolumeCopier
{
    // removeSource: a file is deleted after its copy succeeded (Move).
    // Directories are never removed, because deletes are not recursive: a moved directory is copied and its source is kept.
    public static CopyResult Copy(
        IFileEndpoint source,
        string sourcePath,
        IFileEndpoint destination,
        string destinationPath,
        bool overwrite,
        bool removeSource)
    {
        if (source.IsDirectory(sourcePath))
            return CopyDirectory(source, sourcePath, destination, destinationPath, overwrite);

        var result = CopyFile(source, sourcePath, destination, destinationPath, overwrite);
        if (result == CopyResult.Success && removeSource)
            source.DeleteFile(sourcePath);

        return result;
    }

    private static CopyResult CopyFile(
        IFileEndpoint source,
        string sourcePath,
        IFileEndpoint destination,
        string destinationPath,
        bool overwrite)
    {
        using var content = source.OpenRead(sourcePath);
        return destination.WriteAll(destinationPath, content, overwrite);
    }

    // An existing destination folder is merged into: its files follow the overwrite flag.
    // Exists is reported when some file was skipped; copying goes on with the rest of the tree.
    private static CopyResult CopyDirectory(
        IFileEndpoint source,
        string sourcePath,
        IFileEndpoint destination,
        string destinationPath,
        bool overwrite)
    {
        if (!destination.IsDirectory(destinationPath))
            destination.CreateDirectory(destinationPath);

        var result = CopyResult.Success;

        foreach (var entry in source.List(sourcePath).ToList())
        {
            var from = source.Combine(sourcePath, entry.Name);
            var to = destination.Combine(destinationPath, entry.Name);

            var childResult = entry is ModelDirectory
                ? CopyDirectory(source, from, destination, to, overwrite)
                : CopyFile(source, from, destination, to, overwrite);

            if (childResult == CopyResult.Error)
                return CopyResult.Error;

            if (childResult == CopyResult.Exists)
                result = CopyResult.Exists;
        }

        return result;
    }
}

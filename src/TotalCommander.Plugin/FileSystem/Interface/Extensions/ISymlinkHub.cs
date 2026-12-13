namespace TotalCommander.Plugin.FileSystem.Interface.Extensions;

// Allows a file entry (such as a saved remote connection) to act as a symlink:
// on Enter, Bridge returns FS_EXEC_SYMLINK (-2) so Total Commander enters that path as a directory,
// while F8 deletes only the file entry itself without recursing into its contents.
public interface ISymlinkHub
{
    bool IsSymlink(string path);
}

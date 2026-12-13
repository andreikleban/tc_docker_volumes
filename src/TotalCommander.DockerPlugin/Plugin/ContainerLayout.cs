using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using TotalCommander.Plugin.FileSystem.Models;
using ModelDirectory = TotalCommander.Plugin.FileSystem.Models.Directory;
using ModelFile = TotalCommander.Plugin.FileSystem.Models.File;

namespace TotalCommander.DockerPlugin.Plugin;

// Layout of one container folder (paths relative to the node, e.g. \nginx\...):
//   \<container>\Файлы\...  -> container filesystem, same as before
//   \<container>\Журнал     -> docker logs; Enter opens a console window, nothing is written to the container
public static class ContainerLayout
{
    public const string FilesFolder = "Файлы";
    public const string JournalFile = "Журнал";

    private const char Separator = '\\';

    private static readonly Regex ValidName = new(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant);

    public static IEnumerable<Entry> RootEntries() =>
    [
        new ModelDirectory(FilesFolder),
        new ModelFile(JournalFile, 0),
    ];

    // Docker container names only; the name reaches a console command line, so nothing else is accepted.
    public static bool IsValidName(string name) => ValidName.IsMatch(name);

    // \<container> alone: the container folder itself.
    public static bool IsContainerRoot(string rest) => Segments(rest).Length == 1;

    // \<container>\Журнал -> the container name; otherwise false.
    public static bool IsJournal(string rest, out string container)
    {
        var parts = Segments(rest);
        container = parts.Length > 0 ? parts[0] : string.Empty;

        return parts.Length == 2 && Same(parts[1], JournalFile);
    }

    // \<c>\Файлы\a\b -> \<c>\a\b, \<c>\Файлы -> \<c>. Anything outside Файлы gives null.
    public static string? FilesRest(string rest)
    {
        var parts = Segments(rest);
        if (parts.Length < 2 || !Same(parts[1], FilesFolder))
            return null;

        return Separator + string.Join(Separator, parts.Where((_, index) => index != 1));
    }

    private static string[] Segments(string rest) =>
        rest.Split(Separator, StringSplitOptions.RemoveEmptyEntries);

    private static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}

using System;
using System.Linq;

namespace TotalCommander.DockerPlugin.Volumes;

public sealed record VolumePath(string? VolumeName, string RelativePath)
{
    private const char Separator = '\\';

    // Names are not trimmed: a file name with leading or trailing spaces must not be resolved to another entry.
    private const StringSplitOptions Options = StringSplitOptions.RemoveEmptyEntries;

    public static VolumePath Parse(string path)
    {
        var parts = path.Split(Separator, Options);

        if (parts.Length == 0)
            return new VolumePath(null, string.Empty);

        var relative = parts.Length > 1 ? string.Join(Separator, parts.Skip(1)) : string.Empty;

        return new VolumePath(parts[0], relative);
    }
}

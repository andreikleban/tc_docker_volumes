using System;

namespace TotalCommander.Plugin.FileSystem.Interface.Extensions;

public interface IIconHub
{
    IntPtr ExtractIcon(string remoteName, bool small);
}

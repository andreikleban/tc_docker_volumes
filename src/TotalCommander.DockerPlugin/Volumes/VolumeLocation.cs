namespace TotalCommander.DockerPlugin.Volumes;

public sealed record VolumeLocation(string Name, string WindowsPath, bool IsActive = false);

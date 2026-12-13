namespace TotalCommander.DockerPlugin.Volumes;

public sealed record VolumeLocation(string Name, string WindowsPath, bool IsActive = false, string? ContainerName = null, string? LinuxMountpoint = null)
{
    public string DisplayName => string.IsNullOrEmpty(ContainerName) ? Name : $"{Name} ({ContainerName})";
}

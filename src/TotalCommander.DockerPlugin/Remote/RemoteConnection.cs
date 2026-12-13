namespace TotalCommander.DockerPlugin.Remote;

public sealed record RemoteConnection(string Name, string Host, string? User, int Port = 22, string? IdentityFile = null);

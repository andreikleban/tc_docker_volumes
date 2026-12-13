using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TotalCommander.DockerPlugin.Remote;

public interface IConnectionStore
{
    IReadOnlyList<RemoteConnection> Load();

    void Save(IReadOnlyList<RemoteConnection> connections);
}

// Stores connection parameters only. Passwords are never persisted: authentication is by key or ~/.ssh/config.
public sealed class ConnectionStore : IConnectionStore
{
    private readonly string _filePath;

    public ConnectionStore(string filePath)
    {
        _filePath = filePath;
    }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "tc_docker", "connections.json");

    public static string? ValidateName(string name, IReadOnlyList<RemoteConnection> existing)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Name is required";

        if (name.Contains('\\'))
            return "Name must not contain '\\'";

        if (existing.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
            return $"Connection '{name}' already exists";

        return null;
    }

    public IReadOnlyList<RemoteConnection> Load()
    {
        if (!File.Exists(_filePath))
            return [];

        try
        {
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize(json, ConnectionJsonContext.Default.ListRemoteConnection) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public void Save(IReadOnlyList<RemoteConnection> connections)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(connections.ToList(), ConnectionJsonContext.Default.ListRemoteConnection);
        File.WriteAllText(_filePath, json);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<RemoteConnection>))]
internal sealed partial class ConnectionJsonContext : JsonSerializerContext
{
}

using System;
using Console = TotalCommander.Plugin.Infrastructure.Console.Console;

namespace TotalCommander.DockerPlugin.Docker;

public sealed class LocalDockerCli : IDockerCli
{
    private readonly Console _console = new("docker");

    public string? Run(params string[] args) => _console.Execute(args);

    public string? RunShell(string shellCommand, byte[]? stdin = null) =>
        throw new NotSupportedException("Shell commands are only supported on remote hosts.");
}

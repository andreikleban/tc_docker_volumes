using System.Linq;
using System.Text;
using TotalCommander.DockerPlugin.Remote;
using TotalCommander.Plugin.Shared.Infrastructure.Logger;

namespace TotalCommander.DockerPlugin.Docker;

// Every docker argument is quoted before it reaches the remote shell.
public sealed class RemoteDockerCli(ISshSession session) : IDockerCli
{
    private readonly ILogger _logger = new TraceLogger("remote.log");

    public string? Run(params string[] args)
    {
        var command = PosixQuote.Join(new[] { "docker" }.Concat(args));

        return Check(session.Execute(command), command);
    }

    public string? RunShell(string shellCommand, byte[]? stdin = null) =>
        Check(session.Execute(shellCommand, stdin), shellCommand);

    private string? Check(SshResult result, string command)
    {
        if (result.ExitCode == 0)
            return Encoding.UTF8.GetString(result.Stdout);

        _logger.LogError($"Remote command failed (exit {result.ExitCode}): {command}: {result.Stderr}");
        return null;
    }
}

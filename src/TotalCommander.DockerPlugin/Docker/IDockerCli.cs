namespace TotalCommander.DockerPlugin.Docker;

// Runs docker commands either on this machine or on a remote host over SSH.
public interface IDockerCli
{
    // Arguments of the docker CLI. Returns null when the command fails.
    string? Run(params string[] args);

    // Raw shell command on the remote host (sudo, base64, ...). Not available locally.
    string? RunShell(string shellCommand, byte[]? stdin = null);
}

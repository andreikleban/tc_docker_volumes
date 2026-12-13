using System.Collections.Generic;
using System.Text;

namespace TotalCommander.DockerPlugin.Remote;

// Arguments for ssh.exe. Non-interactive by design: a plugin cannot answer password or host-key prompts.
// StrictHostKeyChecking=accept-new is deliberately absent: an unknown host key must be accepted by the user once.
public static class SshArguments
{
    public static string Build(RemoteConnection connection)
    {
        var sb = new StringBuilder();
        sb.Append("-T -o BatchMode=yes -o ConnectTimeout=5 -o ServerAliveInterval=15");

        if (connection.Port != 22)
            sb.Append(" -p ").Append(connection.Port);

        if (!string.IsNullOrWhiteSpace(connection.IdentityFile))
            sb.Append(" -i \"").Append(connection.IdentityFile).Append('"');

        var target = string.IsNullOrWhiteSpace(connection.User)
            ? connection.Host
            : $"{connection.User}@{connection.Host}";

        sb.Append(' ').Append(target).Append(" sh");

        return sb.ToString();
    }
}

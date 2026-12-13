using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TotalCommander.DockerPlugin.Remote;

// Raw values typed into the dialog. Port stays text until validated.
public sealed record ConnectionForm(string Name, string Host, string User, string Port, string IdentityFile);

public static class ConnectionFormValidator
{
    public static IReadOnlyList<string> Validate(ConnectionForm form, IReadOnlyList<RemoteConnection> existing)
    {
        var errors = new List<string>();

        var nameError = ConnectionStore.ValidateName(form.Name, existing);
        if (nameError is not null)
            errors.Add(nameError);

        if (string.IsNullOrWhiteSpace(form.Host))
            errors.Add("Host is required");
        else if (form.Host.Any(char.IsWhiteSpace))
            errors.Add("Host must not contain spaces");

        if (!int.TryParse(form.Port, out var port) || port is < 1 or > 65535)
            errors.Add("Port must be between 1 and 65535");

        if (!string.IsNullOrWhiteSpace(form.IdentityFile) && !File.Exists(form.IdentityFile))
            errors.Add("Identity file not found");

        return errors;
    }

    public static RemoteConnection ToConnection(ConnectionForm form) => new(
        Name: form.Name.Trim(),
        Host: form.Host.Trim(),
        User: string.IsNullOrWhiteSpace(form.User) ? null : form.User.Trim(),
        Port: int.Parse(form.Port),
        IdentityFile: string.IsNullOrWhiteSpace(form.IdentityFile) ? null : form.IdentityFile.Trim());
}

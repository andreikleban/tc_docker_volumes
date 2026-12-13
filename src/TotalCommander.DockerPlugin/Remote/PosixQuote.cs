using System.Collections.Generic;
using System.Linq;

namespace TotalCommander.DockerPlugin.Remote;

// Every value sent to the remote shell goes through here: single quotes disable all expansion.
public static class PosixQuote
{
    public static string Arg(string value) => "'" + value.Replace("'", @"'\''") + "'";

    public static string Join(IEnumerable<string> args) => string.Join(' ', args.Select(Arg));
}

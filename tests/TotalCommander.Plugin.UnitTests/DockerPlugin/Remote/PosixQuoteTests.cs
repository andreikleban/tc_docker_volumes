using FluentAssertions;
using TotalCommander.DockerPlugin.Remote;
using Xunit;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class PosixQuoteTests
{
    [Theory]
    [InlineData("plain", "'plain'")]
    [InlineData("it's", @"'it'\''s'")]
    [InlineData("$HOME", "'$HOME'")]
    [InlineData("a;rm -rf /", "'a;rm -rf /'")]
    [InlineData("", "''")]
    public void Arg_QuotesForPosixShell(string input, string expected)
    {
        PosixQuote.Arg(input).Should().Be(expected);
    }

    [Fact]
    public void Join_SeparatesArgsWithSpaces()
    {
        PosixQuote.Join(["docker", "volume", "ls"]).Should().Be("'docker' 'volume' 'ls'");
    }
}

using Shazim.Core.Services;
using Xunit;

namespace Shazim.Tests;

public class LaunchCommandTests
{
    [Theory]
    [InlineData("--shazam", "shazam")]
    [InlineData("--AUTO", "auto")]
    [InlineData("--page=library", "page:library")]
    [InlineData("--page=settings", null)]
    [InlineData("--page=../x", null)]
    [InlineData("shazam", null)]
    public void Parse_KnownCommandsOnly(string arg, string? expected) =>
        Assert.Equal(expected, LaunchCommand.Parse(new[] { "--quiet", arg }));

    [Fact]
    public void Validate_RejectsAnythingElse()
    {
        Assert.Equal("next", LaunchCommand.Validate(" next\n"));
        Assert.Equal("page:stats", LaunchCommand.Validate("page:stats"));
        Assert.Null(LaunchCommand.Validate("page:http://x"));
        Assert.Null(LaunchCommand.Validate(null));
    }
}

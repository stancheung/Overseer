using SmbFleetBrowser.Services;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class SftpPathBuilderTests
{
    [Theory]
    [InlineData("", "/")]
    [InlineData("/", "/")]
    [InlineData("/home/user", "/home/user")]
    [InlineData("/home/user/", "/home/user")]
    [InlineData("home/user", "/home/user")]
    [InlineData("/a/../b/./c", "/b/c")]
    [InlineData("/a/../../b", "/b")]
    public void Normalize_collapses_relative_segments(string input, string expected)
    {
        Assert.Equal(expected, SftpPathBuilder.Normalize(input));
    }

    [Fact]
    public void Combine_and_parent_round_trip()
    {
        var combined = SftpPathBuilder.Combine("/var", "log/app");
        Assert.Equal("/var/log/app", combined);
        Assert.Equal("/var/log", SftpPathBuilder.GetParent(combined));
        Assert.Equal("app", SftpPathBuilder.GetFileName(combined));
    }
}

using SmbFleetBrowser.Services;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class UncPathBuilderTests
{
    [Fact]
    public void ParseSharePath_allows_empty_share()
    {
        var (share, relative) = UncPathBuilder.ParseSharePath("  ");
        Assert.Equal(string.Empty, share);
        Assert.Equal(string.Empty, relative);
    }

    [Theory]
    [InlineData("Data", "Data", "")]
    [InlineData(@"Data\Reports", "Data", @"Reports")]
    [InlineData(@"Share/Sub/Path", "Share", @"Sub\Path")]
    public void ParseSharePath_splits_share_and_relative(string input, string share, string relative)
    {
        var parsed = UncPathBuilder.ParseSharePath(input);
        Assert.Equal(share, parsed.ShareName);
        Assert.Equal(relative, parsed.RelativePath);
    }

    [Fact]
    public void TryParseUnc_parses_server_root()
    {
        Assert.True(UncPathBuilder.TryParseUnc(@"\\10.0.0.5", out var parsed));
        Assert.Equal("10.0.0.5", parsed.Server);
        Assert.Null(parsed.ShareName);
        Assert.Equal(string.Empty, parsed.RelativePath);
        Assert.True(UncPathBuilder.IsServerUnc(@"\\10.0.0.5"));
    }

    [Fact]
    public void TryParseUnc_parses_share_and_folder()
    {
        Assert.True(UncPathBuilder.TryParseUnc(@"\\10.0.0.5\Data\Reports\2024", out var parsed));
        Assert.Equal("10.0.0.5", parsed.Server);
        Assert.Equal("Data", parsed.ShareName);
        Assert.Equal(@"Reports\2024", parsed.RelativePath);
        Assert.True(UncPathBuilder.IsShareRootUnc(@"\\10.0.0.5\Data"));
    }

    [Theory]
    [InlineData(@"\\10.0.0.5\Data\Reports", @"\\10.0.0.5\Data")]
    [InlineData(@"\\10.0.0.5\Data", @"\\10.0.0.5")]
    [InlineData(@"\\10.0.0.5", null)]
    public void GetParentUnc_steps_up_the_tree(string current, string? expected)
    {
        Assert.Equal(expected, UncPathBuilder.GetParentUnc(current));
    }

    [Fact]
    public void CombineDownloadDirectory_uses_remote_folder_name()
    {
        var local = UncPathBuilder.CombineDownloadDirectory(@"C:\Temp", @"\\10.0.0.1\Share\Teams");
        Assert.Equal(Path.Combine(@"C:\Temp", "Teams"), local);
    }

    [Fact]
    public void CombineDownloadFile_uses_remote_file_name()
    {
        var local = UncPathBuilder.CombineDownloadFile(@"C:\Temp", @"\\10.0.0.1\Share\readme.txt");
        Assert.Equal(Path.Combine(@"C:\Temp", "readme.txt"), local);
    }
}

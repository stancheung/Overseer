using System.Runtime.Versioning;
using System.Text;
using SmbFleetBrowser.Services;
using Xunit;

namespace SmbFleetBrowser.Tests;

[SupportedOSPlatform("windows")]
public class RemoteTextFileServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "smbfleet-edit-" + Guid.NewGuid().ToString("N"));

    public RemoteTextFileServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Read_then_write_round_trips_a_crlf_config_file()
    {
        var path = Path.Combine(_root, "server.ini");
        await File.WriteAllTextAsync(path, "[net]\r\nport=445\r\n", new UTF8Encoding(false));

        var service = new WindowsSmbConnectionService();
        var document = await service.ReadTextFileAsync(path);

        Assert.Equal("utf-8", document.EncodingName);
        Assert.Equal("\r\n", document.LineEnding);
        Assert.Contains("port=445", document.Text);

        var edited = document.Text.Replace("port=445", "port=446");
        await service.WriteTextFileAsync(document, edited);

        var onDisk = await File.ReadAllTextAsync(path);
        Assert.Equal("[net]\r\nport=446\r\n", onDisk);
    }

    [Fact]
    public async Task Write_keeps_the_utf8_bom_that_was_detected()
    {
        var path = Path.Combine(_root, "bom.conf");
        var original = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("name=old\r\n")).ToArray();
        await File.WriteAllBytesAsync(path, original);

        var service = new WindowsSmbConnectionService();
        var document = await service.ReadTextFileAsync(path);
        await service.WriteTextFileAsync(document, document.Text.Replace("old", "new"));

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        Assert.Equal("name=new\r\n", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
    }

    [Fact]
    public async Task Read_refuses_a_binary_file()
    {
        var path = Path.Combine(_root, "blob.bin");
        await File.WriteAllBytesAsync(path, [0x00, 0x01, 0x02, 0x03]);

        var service = new WindowsSmbConnectionService();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadTextFileAsync(path));
        Assert.Contains("binary", ex.Message);
    }

    [Fact]
    public async Task Read_reports_a_missing_file()
    {
        var service = new WindowsSmbConnectionService();

        await Assert.ThrowsAsync<FileNotFoundException>(
            () => service.ReadTextFileAsync(Path.Combine(_root, "nope.conf")));
    }

    [Fact]
    public async Task Read_refuses_a_file_larger_than_the_editor_limit()
    {
        var path = Path.Combine(_root, "big.log");
        await File.WriteAllBytesAsync(path, new byte[TextFileCodec.MaxEditableBytes + 16]);

        var service = new WindowsSmbConnectionService();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReadTextFileAsync(path));
        Assert.Contains("2 MB", ex.Message);
    }

    [Fact]
    public async Task Write_replaces_the_whole_file_with_the_edited_text()
    {
        var path = Path.Combine(_root, "appsettings.json");
        await File.WriteAllTextAsync(path, "{\r\n  \"a\": 1\r\n}\r\n");

        var service = new WindowsSmbConnectionService();
        var document = await service.ReadTextFileAsync(path);
        await service.WriteTextFileAsync(document, "{\r\n  \"a\": 2\r\n}\r\n");

        Assert.Equal("{\r\n  \"a\": 2\r\n}\r\n", await File.ReadAllTextAsync(path));
    }
}

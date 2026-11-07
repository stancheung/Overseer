using System.Text;
using SmbFleetBrowser.Services;
using Xunit;

namespace SmbFleetBrowser.Tests;

public class TextFileCodecTests
{
    [Fact]
    public void Decode_detects_utf8_without_bom()
    {
        var bytes = Encoding.UTF8.GetBytes("Listen 80\n");

        var document = TextFileCodec.Decode("app.conf", bytes);

        Assert.Equal("utf-8", document.EncodingName);
        Assert.False(document.HasBom);
        Assert.Equal("\n", document.LineEnding);
    }

    [Fact]
    public void Decode_keeps_utf8_bom_and_does_not_emit_it_as_text()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("key=value")).ToArray();

        var document = TextFileCodec.Decode("app.conf", bytes);

        Assert.True(document.HasBom);
        Assert.Equal("key=value", document.Text);
    }

    [Fact]
    public void Decode_detects_utf16_le_and_text_roundtrips()
    {
        var encoding = new UnicodeEncoding(false, true);
        var payload = encoding.GetPreamble().Concat(encoding.GetBytes("Port=5900")).ToArray();

        var document = TextFileCodec.Decode("legacy.ini", payload);

        Assert.Equal("utf-16-le", document.EncodingName);
        Assert.True(document.HasBom);
        Assert.Equal("Port=5900", document.Text);

        var written = TextFileCodec.Encode(document, "Port=5901");
        Assert.Equal(encoding.GetPreamble(), written.Take(2).ToArray());
        Assert.Equal("Port=5901", encoding.GetString(written, 2, written.Length - 2));
    }

    [Fact]
    public void Decode_falls_back_to_latin1_for_non_utf8_bytes()
    {
        // 0xE9 is 'é' in ISO-8859-1 and invalid on its own in UTF-8.
        var bytes = new byte[] { 0x63, 0x61, 0x66, 0xE9, 0x0A };

        var document = TextFileCodec.Decode("ansi.txt", bytes);

        Assert.Equal("iso-8859-1", document.EncodingName);
        Assert.Contains("caf", document.Text);
        Assert.Equal(bytes, TextFileCodec.Encode(document, document.Text));
    }

    [Fact]
    public void Decode_rejects_binary_files()
    {
        var bytes = new byte[] { 0x4D, 0x5A, 0x00, 0x01, 0x02 };

        var ex = Assert.Throws<InvalidOperationException>(() => TextFileCodec.Decode("setup.exe", bytes));

        Assert.Contains("binary", ex.Message);
    }

    [Fact]
    public void Decode_rejects_files_over_the_edit_limit()
    {
        var bytes = new byte[TextFileCodec.MaxEditableBytes + 1];

        var ex = Assert.Throws<InvalidOperationException>(() => TextFileCodec.Decode("huge.log", bytes));

        Assert.Contains("2 MB", ex.Message);
    }

    [Fact]
    public void Encode_preserves_crlf_line_endings()
    {
        var document = TextFileCodec.Decode("win.ini", Encoding.UTF8.GetBytes("[section]\r\nkey=1\r\n"));

        var written = Encoding.UTF8.GetString(TextFileCodec.Encode(document, "[section]\nkey=2\n"));

        Assert.Equal("[section]\r\nkey=2\r\n", written);
    }

    [Fact]
    public void Encode_preserves_lf_line_endings_for_unix_style_configs()
    {
        var document = TextFileCodec.Decode("smb.conf", Encoding.UTF8.GetBytes("[global]\nworkgroup = X\n"));

        var written = Encoding.UTF8.GetString(TextFileCodec.Encode(document, "[global]\r\nworkgroup = Y\r\n"));

        Assert.Equal("[global]\nworkgroup = Y\n", written);
    }

    [Fact]
    public void Encode_re_adds_the_utf8_bom_when_the_file_had_one()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("a=1")).ToArray();
        var document = TextFileCodec.Decode("bom.conf", bytes);

        var written = TextFileCodec.Encode(document, "a=2");

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, written.Take(3).ToArray());
        Assert.Equal("a=2", Encoding.UTF8.GetString(written, 3, written.Length - 3));
    }

    [Theory]
    [InlineData("a\r\nb\r\n", "\r\n")]
    [InlineData("a\nb\n", "\n")]
    [InlineData("a\rb\r", "\r")]
    [InlineData("no newline", "\r\n")]
    public void DetectLineEnding_picks_the_dominant_sequence(string text, string expected)
    {
        Assert.Equal(expected, TextFileCodec.DetectLineEnding(text));
    }
}

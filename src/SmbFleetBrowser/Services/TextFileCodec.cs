using System.Text;
using SmbFleetBrowser.Models;

namespace SmbFleetBrowser.Services;

/// <summary>
/// Detects, decodes and re-encodes small text files so a remote config file keeps its exact
/// encoding, BOM and line endings after an edit round-trip.
/// </summary>
public static class TextFileCodec
{
    /// <summary>Files larger than this are refused by the editor instead of loading megabytes into a TextBox.</summary>
    public const long MaxEditableBytes = 2 * 1024 * 1024;

    private const int BinarySampleBytes = 8192;

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] Utf16LeBom = [0xFF, 0xFE];
    private static readonly byte[] Utf16BeBom = [0xFE, 0xFF];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static RemoteTextDocument Decode(string fullPath, byte[] bytes, DateTimeOffset? modifiedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        if (bytes.LongLength > MaxEditableBytes)
        {
            throw new InvalidOperationException(
                $"\"{Path.GetFileName(fullPath)}\" is {bytes.LongLength / (1024.0 * 1024.0):0.#} MB. The editor opens text files up to 2 MB.");
        }

        var (encodingName, hasBom) = DetectEncoding(bytes);

        if (!LooksLikeText(bytes, encodingName))
        {
            throw new InvalidOperationException(
                $"\"{Path.GetFileName(fullPath)}\" looks like a binary file. Only text files can be edited here.");
        }

        var text = DecodeText(bytes, encodingName, hasBom);

        return new RemoteTextDocument
        {
            FullPath = fullPath,
            Text = text,
            EncodingName = encodingName,
            HasBom = hasBom,
            LineEnding = DetectLineEnding(text),
            SizeBytes = bytes.LongLength,
            ModifiedUtc = modifiedUtc
        };
    }

    public static byte[] Encode(RemoteTextDocument document, string text)
    {
        ArgumentNullException.ThrowIfNull(document);
        text ??= string.Empty;

        var normalized = NormalizeNewLines(text, document.LineEnding);

        return document.EncodingName switch
        {
            "utf-16-le" => WithPreamble(new UnicodeEncoding(bigEndian: false, byteOrderMark: false).GetBytes(normalized), Utf16LeBom, document.HasBom),
            "utf-16-be" => WithPreamble(new UnicodeEncoding(bigEndian: true, byteOrderMark: false).GetBytes(normalized), Utf16BeBom, document.HasBom),
            "iso-8859-1" => Encoding.Latin1.GetBytes(normalized),
            _ => WithPreamble(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(normalized), Utf8Bom, document.HasBom)
        };
    }

    /// <summary>Rewrites every newline sequence into <paramref name="lineEnding"/> so the file keeps its original format.</summary>
    public static string NormalizeNewLines(string text, string lineEnding)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return lineEnding == "\n"
            ? normalized
            : normalized.Replace("\n", lineEnding, StringComparison.Ordinal);
    }

    public static (string EncodingName, bool HasBom) DetectEncoding(byte[] bytes)
    {
        if (StartsWith(bytes, Utf8Bom))
        {
            return ("utf-8", true);
        }

        if (StartsWith(bytes, Utf16LeBom))
        {
            return ("utf-16-le", true);
        }

        if (StartsWith(bytes, Utf16BeBom))
        {
            return ("utf-16-be", true);
        }

        return (IsValidUtf8(bytes) ? "utf-8" : "iso-8859-1", false);
    }

    public static string DetectLineEnding(string text)
    {
        var crlf = 0;
        var lf = 0;
        var cr = 0;

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    crlf++;
                    i++;
                }
                else
                {
                    cr++;
                }
            }
            else if (text[i] == '\n')
            {
                lf++;
            }
        }

        if (crlf == 0 && lf == 0 && cr == 0)
        {
            return "\r\n";
        }

        if (crlf >= lf && crlf >= cr)
        {
            return "\r\n";
        }

        return lf >= cr ? "\n" : "\r";
    }

    private static string DecodeText(byte[] bytes, string encodingName, bool hasBom)
    {
        var offset = hasBom ? BomLength(encodingName) : 0;
        var payload = offset == 0 ? bytes : bytes[offset..];

        return encodingName switch
        {
            "utf-16-le" => new UnicodeEncoding(bigEndian: false, byteOrderMark: false).GetString(payload),
            "utf-16-be" => new UnicodeEncoding(bigEndian: true, byteOrderMark: false).GetString(payload),
            "iso-8859-1" => Encoding.Latin1.GetString(payload),
            _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetString(payload)
        };
    }

    private static int BomLength(string encodingName) => encodingName switch
    {
        "utf-16-le" or "utf-16-be" => 2,
        _ => 3
    };

    private static bool LooksLikeText(byte[] bytes, string encodingName)
    {
        // UTF-16 legitimately contains NUL bytes, so the usual NUL sniff does not apply.
        if (encodingName.StartsWith("utf-16", StringComparison.Ordinal))
        {
            return true;
        }

        var sample = Math.Min(bytes.Length, BinarySampleBytes);
        for (var i = 0; i < sample; i++)
        {
            if (bytes[i] == 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidUtf8(byte[] bytes)
    {
        try
        {
            _ = StrictUtf8.GetCharCount(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool StartsWith(byte[] bytes, byte[] prefix) =>
        bytes.Length >= prefix.Length && bytes.AsSpan(0, prefix.Length).SequenceEqual(prefix);

    private static byte[] WithPreamble(byte[] payload, byte[] preamble, bool include)
    {
        if (!include)
        {
            return payload;
        }

        var result = new byte[preamble.Length + payload.Length];
        preamble.CopyTo(result, 0);
        payload.CopyTo(result, preamble.Length);
        return result;
    }
}

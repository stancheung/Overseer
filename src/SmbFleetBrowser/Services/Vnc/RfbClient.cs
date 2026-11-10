using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace SmbFleetBrowser.Services.Vnc;

public sealed class RfbException : Exception
{
    public RfbException(string message) : base(message)
    {
    }

    public RfbException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

public readonly record struct FramebufferRect(int X, int Y, int Width, int Height);

/// <summary>
/// Minimal RFB (VNC) 3.8 client: NO-AUTH and VNC-auth handshake, raw/copy-rect framebuffer updates into a
/// 32-bit BGRX buffer, and pointer/keyboard passthrough. No Tight/ZRLE, no TLS — enough for a LAN desktop view.
/// </summary>
public sealed class RfbClient : IDisposable
{
    private const int SecurityTypeNone = 1;
    private const int SecurityTypeVncAuth = 2;

    private const int EncodingRaw = 0;
    private const int EncodingCopyRect = 1;
    private const int EncodingDesktopSize = -223;

    private const int ClientMessageSetSw = 10;
    private const int ServerMessageResizeFramebuffer = 4;

    private static readonly byte[] ClientVersion = Encoding.ASCII.GetBytes("RFB 003.008\n");

    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private byte[] _framebuffer = [];
    private int _stride;
    private string _negotiatedVersion = "3.8";
    private bool _disposed;

    public string ServerName { get; private set; } = string.Empty;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool IsConnected => _stream is not null;

    /// <summary>32-bit pixels in BGRX order, <see cref="Width"/> * <see cref="Height"/> * 4 bytes.</summary>
    public byte[] Framebuffer => _framebuffer;

    public async Task ConnectAsync(string host, int port, string? password, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        _tcp = new TcpClient { NoDelay = true };
        try
        {
            await _tcp.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            _stream = _tcp.GetStream();

            var protocolVersion = await ReadVersionAsync(cancellationToken).ConfigureAwait(false);
            _negotiatedVersion = protocolVersion;
            await WriteAsync(ClientVersion, cancellationToken).ConfigureAwait(false);

            await AuthenticateAsync(protocolVersion, password, cancellationToken).ConfigureAwait(false);
            await InitializeSessionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not RfbException)
        {
            CleanUp();
            throw new RfbException($"Cannot connect to the VNC server at {host}:{port} — {ex.Message}", ex);
        }
        catch (Exception)
        {
            CleanUp();
            throw;
        }
    }

    private async Task<string> ReadVersionAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[12];
        await ReadExactAsync(buffer, cancellationToken).ConfigureAwait(false);

        var text = Encoding.ASCII.GetString(buffer);
        if (!text.StartsWith("RFB ", StringComparison.Ordinal) || text.Length < 11)
        {
            throw new RfbException($"The service on this port is not a VNC server (got \"{text.Trim()}\").");
        }

        return text.Substring(4, 7);
    }

    private async Task AuthenticateAsync(string protocolVersion, string? password, CancellationToken cancellationToken)
    {
        if (versionAtLeast(protocolVersion, 3, 7))
        {
            var countBuffer = new byte[1];
            await ReadExactAsync(countBuffer, cancellationToken).ConfigureAwait(false);

            var count = countBuffer[0];
            if (count == 0)
            {
                throw new RfbException(await ReadReasonAsync(cancellationToken).ConfigureAwait(false));
            }

            var types = new byte[count];
            await ReadExactAsync(types, cancellationToken).ConfigureAwait(false);

            var chosen = types.Contains((byte)SecurityTypeNone)
                ? SecurityTypeNone
                : types.Contains((byte)SecurityTypeVncAuth) && !string.IsNullOrEmpty(password)
                    ? SecurityTypeVncAuth
                    : -1;

            if (chosen < 0)
            {
                var offered = string.Join(", ", types.Select(DescribeSecurityType));
                throw new RfbException(
                    types.Contains((byte)SecurityTypeVncAuth)
                        ? $"The VNC server requires a password. Add a VNC password for this host. Offered security types: {offered}."
                        : $"No supported VNC security type. Offered: {offered}.");
            }

            await WriteAsync([(byte)chosen], cancellationToken).ConfigureAwait(false);
            await CompleteSecurityHandshakeAsync(chosen, password, cancellationToken).ConfigureAwait(false);
            return;
        }

        // RFB 3.3: the server dictates a single security type.
        var typeBuffer = new byte[4];
        await ReadExactAsync(typeBuffer, cancellationToken).ConfigureAwait(false);
        var type = BinaryPrimitives.ReadUInt32BigEndian(typeBuffer);

        if (type == 0)
        {
            throw new RfbException(await ReadReasonAsync(cancellationToken).ConfigureAwait(false));
        }

        if (type is not (SecurityTypeNone or SecurityTypeVncAuth))
        {
            throw new RfbException($"Unsupported VNC security type {type} offered by an RFB 3.3 server.");
        }

        await CompleteSecurityHandshakeAsync((int)type, password, cancellationToken).ConfigureAwait(false);
    }

    private async Task CompleteSecurityHandshakeAsync(int securityType, string? password, CancellationToken cancellationToken)
    {
        if (securityType == SecurityTypeVncAuth)
        {
            if (string.IsNullOrEmpty(password))
            {
                throw new RfbException("The VNC server requires a password. Add a VNC password for this host.");
            }

            var challenge = new byte[16];
            await ReadExactAsync(challenge, cancellationToken).ConfigureAwait(false);
            await WriteAsync(EncryptChallenge(challenge, password), cancellationToken).ConfigureAwait(false);
        }

        if (securityType == SecurityTypeVncAuth || versionAtLeast(_negotiatedVersion, 3, 8))
        {
            var resultBuffer = new byte[4];
            await ReadExactAsync(resultBuffer, cancellationToken).ConfigureAwait(false);
            var result = BinaryPrimitives.ReadUInt32BigEndian(resultBuffer);

            if (result != 0)
            {
                var reason = await ReadReasonAsync(cancellationToken).ConfigureAwait(false);
                if (securityType == SecurityTypeVncAuth && result == 1)
                {
                    throw new RfbException($"The VNC server rejected the password. {reason}".Trim());
                }

                throw new RfbException($"VNC authentication failed: {reason}".Trim());
            }
        }
    }

    private async Task InitializeSessionAsync(CancellationToken cancellationToken)
    {
        // shared=1 so we do not disconnect other viewers.
        await WriteAsync([1], cancellationToken).ConfigureAwait(false);

        // ServerInit = width(2) + height(2) + server pixel format(16), then name-length(4) + name.
        var header = new byte[20];
        await ReadExactAsync(header, cancellationToken).ConfigureAwait(false);

        Width = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0));
        Height = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));

        if (Width == 0 || Height == 0)
        {
            throw new RfbException("The VNC server reported an empty framebuffer.");
        }

        var nameLengthBuffer = new byte[4];
        await ReadExactAsync(nameLengthBuffer, cancellationToken).ConfigureAwait(false);
        var nameLength = BinaryPrimitives.ReadUInt32BigEndian(nameLengthBuffer);

        if (nameLength > 0)
        {
            if (nameLength > 64 * 1024)
            {
                throw new RfbException("The VNC server sent an implausible desktop name.");
            }

            var nameBytes = new byte[nameLength];
            await ReadExactAsync(nameBytes, cancellationToken).ConfigureAwait(false);
            ServerName = Encoding.UTF8.GetString(nameBytes).TrimEnd('\0');
        }

        _stride = Width * 4;
        _framebuffer = new byte[_stride * Height];

        await SendSetPixelFormatAsync(cancellationToken).ConfigureAwait(false);
        await SendSetEncodingsAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task SendSetPixelFormatAsync(CancellationToken cancellationToken)
    {
        // 32bpp / depth 24 / little-endian true colour with shifts 16,8,0 gives BGRX bytes — Avalonia's Bgra8888.
        var message = new byte[20];
        message[0] = 0;
        message[4] = 32;
        message[5] = 24;
        message[6] = 0;
        message[7] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(8), 255);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(10), 255);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(12), 255);
        message[14] = 16;
        message[15] = 8;
        message[16] = 0;

        await WriteAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendSetEncodingsAsync(CancellationToken cancellationToken)
    {
        var message = new byte[4 + 3 * 4];
        message[0] = 2;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), 3);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(4), EncodingRaw);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(8), EncodingCopyRect);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(12), EncodingDesktopSize);

        await WriteAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// UltraVNC monitor / full-desktop cycle (<c>rfbSetSW</c>, client message type 10).
    /// Wire layout: CARD8 type=10, CARD8 status, CARD16 x, CARD16 y (multi-byte fields big-endian).
    /// The UltraVNC viewer toolbar sends <c>SendSW(9999,9999)</c> → status 0, x=1, y=1.
    /// </summary>
    public Task SendUltraVncSwitchMonitorAsync(CancellationToken cancellationToken = default)
    {
        var message = new byte[6];
        message[0] = ClientMessageSetSw;
        message[1] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), 1);

        return IsConnected ? WriteAsync(message, cancellationToken) : Task.CompletedTask;
    }

    private void ApplyFramebufferResize(int newWidth, int newHeight)
    {
        if (newWidth <= 0 || newHeight <= 0)
        {
            throw new RfbException("The VNC server reported an empty framebuffer.");
        }

        Width = newWidth;
        Height = newHeight;
        _stride = newWidth * 4;
        _framebuffer = new byte[_stride * newHeight];
    }

    public Task RequestUpdateAsync(bool incremental, CancellationToken cancellationToken = default)
    {
        var message = new byte[10];
        message[0] = 3;
        message[1] = (byte)(incremental ? 1 : 0);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), 0);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(6), (ushort)Width);
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(8), (ushort)Height);

        return WriteAsync(message, cancellationToken);
    }

    /// <summary>Reads one server message. Framebuffer pixels land in <see cref="Framebuffer"/>.</summary>
    /// <returns>The rectangles that changed, or an empty list for non-framebuffer messages.</returns>
    public async Task<IReadOnlyList<FramebufferRect>> ReadMessageAsync(CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        await ReadExactAsync(header, cancellationToken).ConfigureAwait(false);

        switch (header[0])
        {
            case 0:
                return await ReadFramebufferUpdateAsync(header, cancellationToken).ConfigureAwait(false);
            case 1:
                await SkipColourMapAsync(cancellationToken).ConfigureAwait(false);
                return [];
            case 2:
                return [];
            case 3:
                await ReadServerCutTextAsync(cancellationToken).ConfigureAwait(false);
                return [];
            case ServerMessageResizeFramebuffer:
                await ReadResizeFramebufferAsync(header, cancellationToken).ConfigureAwait(false);
                return [];
            default:
                throw new RfbException($"Unexpected VNC server message type {header[0]}.");
        }
    }

    private async Task ReadResizeFramebufferAsync(byte[] header, CancellationToken cancellationToken)
    {
        // UltraVNC rfbResizeFrameBuffer: pad1 plus framebuffer width/height (6 bytes total after type).
        var tail = new byte[2];
        await ReadExactAsync(tail, cancellationToken).ConfigureAwait(false);

        var newWidth = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
        var newHeight = BinaryPrimitives.ReadUInt16BigEndian(tail);
        ApplyFramebufferResize(newWidth, newHeight);
    }

    private async Task<IReadOnlyList<FramebufferRect>> ReadFramebufferUpdateAsync(byte[] header, CancellationToken cancellationToken)
    {
        var rectCount = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2));
        var rects = new List<FramebufferRect>(rectCount);
        var rectHeader = new byte[12];

        for (var i = 0; i < rectCount; i++)
        {
            await ReadExactAsync(rectHeader, cancellationToken).ConfigureAwait(false);

            var x = BinaryPrimitives.ReadUInt16BigEndian(rectHeader.AsSpan(0));
            var y = BinaryPrimitives.ReadUInt16BigEndian(rectHeader.AsSpan(2));
            var width = BinaryPrimitives.ReadUInt16BigEndian(rectHeader.AsSpan(4));
            var height = BinaryPrimitives.ReadUInt16BigEndian(rectHeader.AsSpan(6));
            var encoding = BinaryPrimitives.ReadInt32BigEndian(rectHeader.AsSpan(8));

            if (encoding == EncodingDesktopSize)
            {
                ApplyFramebufferResize(width, height);
                continue;
            }

            if (x >= Width || y >= Height)
            {
                throw new RfbException($"The VNC server sent an update outside the framebuffer ({x},{y}).");
            }

            width = (ushort)Math.Min(width, Width - x);
            height = (ushort)Math.Min(height, Height - y);

            switch (encoding)
            {
                case EncodingRaw:
                    await ReadRawRectAsync(x, y, width, height, cancellationToken).ConfigureAwait(false);
                    rects.Add(new FramebufferRect(x, y, width, height));
                    break;
                case EncodingCopyRect:
                    await ReadCopyRectAsync(x, y, width, height, cancellationToken).ConfigureAwait(false);
                    rects.Add(new FramebufferRect(x, y, width, height));
                    break;
                default:
                    throw new RfbException(
                        $"The VNC server used encoding {encoding}, which this viewer does not support. Configure the server to allow raw encoding.");
            }
        }

        return rects;
    }

    private async Task ReadRawRectAsync(int x, int y, int width, int height, CancellationToken cancellationToken)
    {
        if (width == 0 || height == 0)
        {
            return;
        }

        var rowBytes = width * 4;
        var buffer = new byte[rowBytes * height];
        await ReadExactAsync(buffer, cancellationToken).ConfigureAwait(false);

        for (var row = 0; row < height; row++)
        {
            Buffer.BlockCopy(buffer, row * rowBytes, _framebuffer, (y + row) * _stride + x * 4, rowBytes);
        }
    }

    private async Task ReadCopyRectAsync(int x, int y, int width, int height, CancellationToken cancellationToken)
    {
        var buffer = new byte[4];
        await ReadExactAsync(buffer, cancellationToken).ConfigureAwait(false);

        var sourceX = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(0));
        var sourceY = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2));
        var rowBytes = width * 4;

        // Snapshot first: the regions may overlap.
        var copy = new byte[rowBytes * height];
        for (var row = 0; row < height; row++)
        {
            Buffer.BlockCopy(_framebuffer, (sourceY + row) * _stride + sourceX * 4, copy, row * rowBytes, rowBytes);
        }

        for (var row = 0; row < height; row++)
        {
            Buffer.BlockCopy(copy, row * rowBytes, _framebuffer, (y + row) * _stride + x * 4, rowBytes);
        }
    }

    private async Task SkipColourMapAsync(CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await ReadExactAsync(header, cancellationToken).ConfigureAwait(false);
        var colours = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
        var skip = new byte[colours * 6];
        await ReadExactAsync(skip, cancellationToken).ConfigureAwait(false);
    }

    private async Task ReadServerCutTextAsync(CancellationToken cancellationToken)
    {
        var header = new byte[8];
        await ReadExactAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));

        if (length > 1024 * 1024)
        {
            throw new RfbException("The VNC server sent an oversized clipboard payload.");
        }

        if (length == 0)
        {
            return;
        }

        // Clipboard sync is out of scope; the payload still has to be drained off the stream.
        var payload = new byte[length];
        await ReadExactAsync(payload, cancellationToken).ConfigureAwait(false);
    }

    public Task SendPointerAsync(int x, int y, int buttonMask, CancellationToken cancellationToken = default)
    {
        var message = new byte[6];
        message[0] = 5;
        message[1] = (byte)buttonMask;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), (ushort)Math.Clamp(x, 0, Math.Max(0, Width - 1)));
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(4), (ushort)Math.Clamp(y, 0, Math.Max(0, Height - 1)));

        return IsConnected ? WriteAsync(message, cancellationToken) : Task.CompletedTask;
    }

    public Task SendKeyAsync(uint keysym, bool pressed, CancellationToken cancellationToken = default)
    {
        var message = new byte[8];
        message[0] = 4;
        message[1] = (byte)(pressed ? 1 : 0);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(4), keysym);

        return IsConnected ? WriteAsync(message, cancellationToken) : Task.CompletedTask;
    }

    /// <summary>DES-encrypts the server challenge with the bit-reversed VNC password key.</summary>
    public static byte[] EncryptChallenge(byte[] challenge, string password)
    {
        if (challenge.Length != 16)
        {
            throw new ArgumentException("A VNC challenge is 16 bytes.", nameof(challenge));
        }

        using var des = DES.Create();
        des.Mode = CipherMode.ECB;
        des.Padding = PaddingMode.None;

        using var encryptor = des.CreateEncryptor(BuildDesKey(password), null);
        return encryptor.TransformFinalBlock(challenge, 0, challenge.Length);
    }

    public static byte[] BuildDesKey(string password)
    {
        var key = new byte[8];
        var bytes = Encoding.Latin1.GetBytes(password ?? string.Empty);

        for (var i = 0; i < key.Length && i < bytes.Length; i++)
        {
            key[i] = ReverseBits(bytes[i]);
        }

        return key;
    }

    private static byte ReverseBits(byte value)
    {
        value = (byte)(((value & 0xF0) >> 4) | ((value & 0x0F) << 4));
        value = (byte)(((value & 0xCC) >> 2) | ((value & 0x33) << 2));
        return (byte)(((value & 0xAA) >> 1) | ((value & 0x55) << 1));
    }

    private static bool versionAtLeast(string version, int major, int minor)
    {
        var parts = version.Split('.');
        if (parts.Length < 2
            || !int.TryParse(parts[0], out var actualMajor)
            || !int.TryParse(parts[1], out var actualMinor))
        {
            return true;
        }

        return actualMajor > major || (actualMajor == major && actualMinor >= minor);
    }

    private static string DescribeSecurityType(byte type) => type switch
    {
        0 => "invalid",
        1 => "none",
        2 => "vnc-auth",
        16 => "tight",
        18 => "tls",
        19 => "vencrypt",
        20 => "sasl",
        _ => $"type-{type}"
    };

    private async Task<string> ReadReasonAsync(CancellationToken cancellationToken)
    {
        var lengthBuffer = new byte[4];
        await ReadExactAsync(lengthBuffer, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadUInt32BigEndian(lengthBuffer);

        if (length == 0 || length > 64 * 1024)
        {
            return "The VNC server refused the connection without a reason.";
        }

        var text = new byte[length];
        await ReadExactAsync(text, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(text).Trim();
    }

    private Task WriteAsync(byte[] payload, CancellationToken cancellationToken) =>
        WriteAsync(payload.AsMemory(), cancellationToken);

    private async Task WriteAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        var stream = _stream ?? throw new RfbException("The VNC connection is closed.");

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            throw new RfbException("The VNC connection was lost.", ex);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadExactAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var stream = _stream ?? throw new RfbException("The VNC connection is closed.");
        var offset = 0;

        while (offset < buffer.Length)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
                throw new RfbException("The VNC connection was lost.", ex);
            }

            if (read == 0)
            {
                throw new RfbException("The VNC server closed the connection.");
            }

            offset += read;
        }
    }

    private void CleanUp()
    {
        _stream?.Dispose();
        _stream = null;
        _tcp?.Dispose();
        _tcp = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CleanUp();
        _writeLock.Dispose();
    }
}

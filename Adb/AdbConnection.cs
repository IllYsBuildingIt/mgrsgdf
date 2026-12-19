using System.Buffers.Binary;
using System.Text;
using Java.Net;
using Javax.Net.Ssl;

namespace MGRSGDF.Adb;

/// <summary>
/// Minimal ADB protocol client supporting Android 11+ TLS 1.3 (A_STLS) and legacy A_AUTH RSA handshakes.
/// </summary>
public sealed class AdbConnection : IDisposable
{
    private const int CmdCnxn = 0x4E584E43;
    private const int CmdAuth = 0x48545541;
    private const int CmdOpen = 0x4E45504F;
    private const int CmdOkay = 0x59414B4F;
    private const int CmdClse = 0x45534C43;
    private const int CmdWrte = 0x45545257;
    private const int CmdStls = 0x534C5453;

    // ADB protocol 0x01000001 is the "skip checksum" version (Dec 2017): modern adbd
    // writes data_check = 0 and does not validate it, so this client must do the same.
    private const int AdbVersion = 0x01000001;
    private const int AdbStlsVersion = 0x01000000;
    private const int MaxPayload = 1024 * 1024;
    private const int AdbHeaderLength = 24;

    private const int AuthToken = 1;
    private const int AuthSignature = 2;
    private const int AuthRsaPublicKey = 3;

    private readonly AdbKeyManager _keyManager;
    private readonly string _host;
    private readonly int _port;

    private Socket? _plainSocket;
    private SSLSocket? _tlsSocket;
    private Stream? _input;
    private Stream? _output;
    private int _nextLocalId = 1;

    private AdbConnection(AdbKeyManager keyManager, string host, int port)
    {
        _keyManager = keyManager;
        _host = host;
        _port = port;
    }

    public static Task<AdbConnection> ConnectAsync(
        AdbKeyManager keyManager,
        string host,
        int port,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var conn = new AdbConnection(keyManager, host, port);
            try
            {
                conn.ConnectBlocking(cancellationToken);
                return conn;
            }
            catch
            {
                conn.Dispose();
                throw;
            }
        }, cancellationToken);
    }

    public Task<string> ExecuteShellCommandAsync(string command, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ExecuteShellBlocking(command, cancellationToken), cancellationToken);
    }

    public void Dispose()
    {
        try { _input?.Dispose(); } catch { }
        try { _output?.Dispose(); } catch { }
        try { _tlsSocket?.Close(); } catch { }
        try { _plainSocket?.Close(); } catch { }
        _input = null;
        _output = null;
        _tlsSocket = null;
        _plainSocket = null;
    }

    private void ConnectBlocking(CancellationToken cancellationToken)
    {
        _plainSocket = new Socket();
        _plainSocket.Connect(new InetSocketAddress(_host, _port), 5000);
        _plainSocket.TcpNoDelay = true;
        _plainSocket.SoTimeout = 15000;

        using CancellationTokenRegistration cancelReg = cancellationToken.Register(() =>
        {
            try { _plainSocket?.Close(); } catch { }
            try { _tlsSocket?.Close(); } catch { }
        });

        _input = _plainSocket.InputStream ?? throw new InvalidOperationException("ADB input stream unavailable.");
        _output = _plainSocket.OutputStream ?? throw new InvalidOperationException("ADB output stream unavailable.");

        WriteMessage(CmdCnxn, AdbVersion, MaxPayload, Encoding.ASCII.GetBytes("host::\0"));
        AdbPacket response = ReadMessage();

        if (response.Command == CmdStls)
        {
            WriteMessage(CmdStls, AdbStlsVersion, 0, null);

            SSLContext sslContext = _keyManager.CreateConscryptSslContext();
            _tlsSocket = _keyManager.StartTls(sslContext, _plainSocket, _host, _port, 15000);

            _input = _tlsSocket.InputStream ?? throw new InvalidOperationException("ADB TLS input stream unavailable.");
            _output = _tlsSocket.OutputStream ?? throw new InvalidOperationException("ADB TLS output stream unavailable.");

            response = ReadMessage();
        }
        else if (response.Command == CmdAuth)
        {
            if (response.Arg0 != AuthToken || response.Data == null)
                throw new InvalidOperationException("Unexpected ADB AUTH challenge.");

            byte[] signature = _keyManager.SignLegacyAuthToken(response.Data);
            WriteMessage(CmdAuth, AuthSignature, 0, signature);
            response = ReadMessage();

            if (response.Command != CmdCnxn)
            {
                WriteMessage(CmdAuth, AuthRsaPublicKey, 0, _keyManager.GetAdbPublicKey());
                response = ReadMessage();
            }
        }

        if (response.Command != CmdCnxn)
        {
            throw new InvalidOperationException(
                $"ADB handshake failed (command=0x{response.Command:X8}). Ensure Wireless Debugging is paired.");
        }
    }

    private string ExecuteShellBlocking(string command, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int localId = Interlocked.Increment(ref _nextLocalId);
        byte[] serviceBytes = Encoding.UTF8.GetBytes($"shell:{command}\0");

        WriteMessage(CmdOpen, localId, 0, serviceBytes);
        AdbPacket reply = ReadMessage();

        if (reply.Command == CmdClse)
        {
            WriteMessage(CmdClse, localId, reply.Arg0, null);
            return string.Empty;
        }

        if (reply.Command != CmdOkay)
            throw new InvalidOperationException($"ADB shell OPEN failed (command=0x{reply.Command:X8}).");

        int remoteId = reply.Arg0;
        using var outputBuffer = new MemoryStream();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AdbPacket packet = ReadMessage();
            if (packet.Arg1 != localId && packet.Arg0 != remoteId)
                continue;

            if (packet.Command == CmdWrte)
            {
                if (packet.Data is { Length: > 0 })
                    outputBuffer.Write(packet.Data, 0, packet.Data.Length);

                WriteMessage(CmdOkay, localId, packet.Arg0, null);
            }
            else if (packet.Command == CmdClse)
            {
                WriteMessage(CmdClse, localId, packet.Arg0, null);
                break;
            }
            else
            {
                throw new InvalidOperationException($"Unexpected ADB packet 0x{packet.Command:X8} during shell stream.");
            }
        }

        return Encoding.UTF8.GetString(outputBuffer.ToArray());
    }

    private void WriteMessage(int command, int arg0, int arg1, byte[]? data)
    {
        if (_output == null)
            throw new ObjectDisposedException(nameof(AdbConnection));

        int length = data?.Length ?? 0;
        // Protocol version 0x01000001 (which we advertise below) skips payload checksums.
        // adbd ignores the field, and sending a stale sum can confuse strict peers.
        const uint checksum = 0;

        Span<byte> header = stackalloc byte[AdbHeaderLength];
        BinaryPrimitives.WriteInt32LittleEndian(header[0..4], command);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..8], arg0);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..12], arg1);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..16], length);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..20], checksum);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..24], ~command);

        _output.Write(header);
        if (data != null && length > 0)
            _output.Write(data, 0, length);
        _output.Flush();
    }

    private AdbPacket ReadMessage()
    {
        if (_input == null)
            throw new ObjectDisposedException(nameof(AdbConnection));

        byte[] header = new byte[AdbHeaderLength];
        ReadExactly(_input, header);

        int command = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, 4));
        int arg0 = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4));
        int arg1 = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8, 4));
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12, 4));
        uint checksum = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16, 4));
        int magic = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20, 4));

        if (magic != ~command)
            throw new InvalidOperationException("ADB packet magic mismatch.");
        if (length < 0 || length > MaxPayload)
            throw new InvalidOperationException($"ADB packet payload length out of bounds: {length}");

        byte[]? data = null;
        if (length > 0)
        {
            data = new byte[length];
            ReadExactly(_input, data);

            // Since protocol 0x01000001 adbd sends data_check = 0 and does not compute a
            // checksum. Only validate non-zero values so older peers that still populate
            // the field keep working, while modern replies are accepted.
            if (checksum != 0)
            {
                uint actualChecksum = 0;
                for (int i = 0; i < data.Length; i++)
                    actualChecksum += data[i];

                if (actualChecksum != checksum)
                    throw new InvalidOperationException("ADB packet checksum mismatch.");
            }
        }

        return new AdbPacket(command, arg0, arg1, data);
    }

    private static void ReadExactly(Stream stream, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0)
                throw new EndOfStreamException("ADB connection closed.");
            offset += read;
        }
    }

    private readonly record struct AdbPacket(int Command, int Arg0, int Arg1, byte[]? Data);
}

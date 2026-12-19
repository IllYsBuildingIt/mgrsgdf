using System.Buffers.Binary;
using System.Text;
using Java.Net;
using Javax.Net.Ssl;

namespace MGRSGDF.Adb;

/// <summary>
/// Implements Android 11+ Wireless Debugging pairing over Conscrypt TLS 1.3 + BoringSSL SPAKE2 + AES-128-GCM.
/// </summary>
public sealed class AdbPairingClient
{
    private const byte HeaderVersion = 1;
    private const byte PacketTypeSpake2Msg = 0;
    private const byte PacketTypePeerInfo = 1;
    private const byte PeerInfoTypeRsaPubKey = 0;
    private const int PairingHeaderSize = 6;
    private const int MaxPeerInfoSize = 8192;
    private const int MaxPayloadSize = MaxPeerInfoSize * 2;
    private const int ExportedKeySize = 64;
    private const string ExportedKeyLabel = "adb-label\0";

    private readonly AdbKeyManager _keyManager;

    public AdbPairingClient(AdbKeyManager keyManager)
    {
        _keyManager = keyManager;
    }

    public Task PairAsync(string host, int port, string pairingCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("Pairing host cannot be empty.", nameof(host));
        if (port <= 0 || port > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "Invalid pairing port.");

        string cleanCode = pairingCode.Trim();
        if (cleanCode.Length == 0)
            throw new ArgumentException("Pairing code cannot be empty.", nameof(pairingCode));

        return Task.Run(() => PairBlocking(host.Trim(), port, cleanCode, cancellationToken), cancellationToken);
    }

    private void PairBlocking(string host, int port, string pairingCode, CancellationToken cancellationToken)
    {
        using var rawSocket = new Socket();
        rawSocket.Connect(new InetSocketAddress(host, port), 8000);
        rawSocket.TcpNoDelay = true;
        rawSocket.SoTimeout = 10000;

        SSLContext sslContext = _keyManager.CreateConscryptSslContext();
        using SSLSocket sslSocket = _keyManager.StartTls(sslContext, rawSocket, host, port, 10000);

        using CancellationTokenRegistration cancelReg = cancellationToken.Register(() =>
        {
            try { sslSocket.Close(); } catch { }
        });

        byte[] exportedKeyMaterial = _keyManager.ExportKeyingMaterial(sslSocket, ExportedKeyLabel, null, ExportedKeySize)
            ?? throw new InvalidOperationException("Conscrypt failed to export TLS keying material.");

        byte[] codeBytes = Encoding.UTF8.GetBytes(pairingCode);
        byte[] password = new byte[codeBytes.Length + exportedKeyMaterial.Length];
        Buffer.BlockCopy(codeBytes, 0, password, 0, codeBytes.Length);
        Buffer.BlockCopy(exportedKeyMaterial, 0, password, codeBytes.Length, exportedKeyMaterial.Length);

        var auth = new Spake2Ed25519.PairingAuthContext(Spake2Ed25519.Role.Client, password);

        Stream input = sslSocket.InputStream
            ?? throw new InvalidOperationException("TLS input stream unavailable.");
        Stream output = sslSocket.OutputStream
            ?? throw new InvalidOperationException("TLS output stream unavailable.");

        // 1. Exchange SPAKE2 messages.
        WritePacket(output, PacketTypeSpake2Msg, auth.OurMessage);

        (byte msgType, byte[] theirSpakeMsg) = ReadPacket(input);
        if (msgType != PacketTypeSpake2Msg)
            throw new InvalidOperationException($"Unexpected pairing packet type {msgType} during SPAKE2 exchange.");

        using Spake2Ed25519.PairingAes128GcmCipher? cipher = auth.InitCipher(theirSpakeMsg);
        if (cipher == null)
            throw new InvalidOperationException("SPAKE2 verification failed: peer message rejected.");

        // 2. Exchange encrypted PeerInfo (our 524-byte ADB RSA public key).
        byte[] peerInfoPlain = new byte[MaxPeerInfoSize];
        peerInfoPlain[0] = PeerInfoTypeRsaPubKey;
        byte[] pubKey = _keyManager.GetAdbPublicKey();
        int copyLen = Math.Min(pubKey.Length, MaxPeerInfoSize - 1);
        Buffer.BlockCopy(pubKey, 0, peerInfoPlain, 1, copyLen);

        byte[] encryptedPeerInfo = cipher.Encrypt(peerInfoPlain);
        WritePacket(output, PacketTypePeerInfo, encryptedPeerInfo);

        (byte peerPacketType, byte[] theirEncryptedPeerInfo) = ReadPacket(input);
        if (peerPacketType != PacketTypePeerInfo)
            throw new InvalidOperationException($"Unexpected pairing packet type {peerPacketType} during PeerInfo exchange.");

        byte[]? decryptedPeerInfo = cipher.Decrypt(theirEncryptedPeerInfo);
        if (decryptedPeerInfo == null || decryptedPeerInfo.Length != MaxPeerInfoSize)
            throw new InvalidOperationException("Incorrect 6-digit Wireless Debugging pairing code (GCM authentication failed).");

        _keyManager.MarkPaired(true);
    }

    private static void WritePacket(Stream output, byte packetType, byte[] payload)
    {
        Span<byte> header = stackalloc byte[PairingHeaderSize];
        header[0] = HeaderVersion;
        header[1] = packetType;
        BinaryPrimitives.WriteInt32BigEndian(header[2..6], payload.Length);

        output.Write(header);
        output.Write(payload, 0, payload.Length);
        output.Flush();
    }

    private static (byte Type, byte[] Payload) ReadPacket(Stream input)
    {
        byte[] header = new byte[PairingHeaderSize];
        ReadExactly(input, header);

        byte version = header[0];
        if (version != HeaderVersion)
            throw new InvalidOperationException($"Unsupported ADB pairing packet version: {version}");

        byte packetType = header[1];
        int payloadLength = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(2, 4));
        if (payloadLength <= 0 || payloadLength > MaxPayloadSize)
            throw new InvalidOperationException($"Invalid ADB pairing payload length: {payloadLength}");

        byte[] payload = new byte[payloadLength];
        ReadExactly(input, payload);
        return (packetType, payload);
    }

    private static void ReadExactly(Stream stream, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0)
                throw new EndOfStreamException("ADB pairing socket closed unexpectedly.");
            offset += read;
        }
    }
}

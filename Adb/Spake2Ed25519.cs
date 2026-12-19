using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace MGRSGDF.Adb;

/// <summary>
/// Pure C# implementation of BoringSSL's SPAKE2 over Ed25519 (spake25519.cc)
/// paired with AOSP ADB's HKDF-SHA256 + AES-128-GCM framing (pairing_auth.cpp / aes_128_gcm.cpp).
/// </summary>
internal static class Spake2Ed25519
{
    // Field prime p = 2^255 - 19
    private static readonly BigInteger P = (BigInteger.One << 255) - 19;

    // Subgroup order l = 2^252 + 27742317777372353535851937790883648493
    private static readonly BigInteger L =
        (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493");

    // Edwards curve constant d = -121665 / 121666 mod P
    private static readonly BigInteger D = Mod(
        BigInteger.Multiply(-121665, ModInverse(121666, P)));

    // 2 * d mod P (for unified extended addition)
    private static readonly BigInteger D2 = Mod(2 * D);

    // sqrt(-1) mod P = 2^((P - 1) / 4) mod P
    private static readonly BigInteger SqrtM1 = BigInteger.ModPow(2, (P - 1) >> 2, P);

    // Base point B
    private static readonly EdwardsPoint B = DecodePointChecked(
        new byte[]
        {
            0x58, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66,
            0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66,
            0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66,
            0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66, 0x66
        });

    // BoringSSL SPAKE2 M point: 5ada7e4bf6ddd9adb6626d32131c6b5c51a1e347a3478f53cfcf441b88eed12e
    private static readonly EdwardsPoint PointM = DecodePointChecked(
        Convert.FromHexString("5ada7e4bf6ddd9adb6626d32131c6b5c51a1e347a3478f53cfcf441b88eed12e"));

    // BoringSSL SPAKE2 N point: 10e3df0ae37d8e7a99b5fe74b44672103dbddcbd06af680d71329a11693bc778
    private static readonly EdwardsPoint PointN = DecodePointChecked(
        Convert.FromHexString("10e3df0ae37d8e7a99b5fe74b44672103dbddcbd06af680d71329a11693bc778"));

    // AOSP pairing_auth.cpp includes the C-string NUL terminator in sizeof(kClientName) / sizeof(kServerName).
    private static readonly byte[] ClientName = Encoding.ASCII.GetBytes("adb pair client\0");
    private static readonly byte[] ServerName = Encoding.ASCII.GetBytes("adb pair server\0");
    private static readonly byte[] AesGcmHkdfInfo = Encoding.ASCII.GetBytes("adb pairing_auth aes-128-gcm key");

    public readonly record struct EdwardsPoint(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T)
    {
        public static EdwardsPoint Identity => new(BigInteger.Zero, BigInteger.One, BigInteger.One, BigInteger.Zero);
    }

    public enum Role
    {
        Client,
        Server
    }

    public sealed class PairingAuthContext
    {
        private readonly Role _role;
        private readonly byte[] _myName;
        private readonly byte[] _theirName;
        private readonly BigInteger _privateScalar;
        private readonly BigInteger _passwordScalar;
        private readonly byte[] _passwordHash;

        public byte[] OurMessage { get; }

        public PairingAuthContext(Role role, ReadOnlySpan<byte> password)
        {
            if (password.IsEmpty)
                throw new ArgumentException("Pairing password cannot be empty.", nameof(password));

            _role = role;
            if (role == Role.Client)
            {
                _myName = ClientName;
                _theirName = ServerName;
            }
            else
            {
                _myName = ServerName;
                _theirName = ClientName;
            }

            Span<byte> random64 = stackalloc byte[64];
            RandomNumberGenerator.Fill(random64);
            BigInteger rawPrivate = FromLittleEndianUnsigned(random64) % L;
            // Clear cofactor by multiplying by 8 (left_shift_3 in spake25519.cc).
            _privateScalar = rawPrivate << 3;

            _passwordHash = SHA512.HashData(password);
            BigInteger pwReduced = FromLittleEndianUnsigned(_passwordHash) % L;

            // BoringSSL cofactor-clearing hack: add L / 2L / 4L so bottom 3 bits are 0 while congruent mod L.
            BigInteger pwScalar = pwReduced;
            if ((pwScalar & 1) != 0) pwScalar += L;
            if ((pwScalar & 2) != 0) pwScalar += L << 1;
            if ((pwScalar & 4) != 0) pwScalar += L << 2;
            _passwordScalar = pwScalar;

            EdwardsPoint maskGenerator = role == Role.Client ? PointM : PointN;
            EdwardsPoint pPoint = ScalarMult(B, _privateScalar);
            EdwardsPoint maskPoint = ScalarMult(maskGenerator, _passwordScalar);
            EdwardsPoint pStar = Add(pPoint, maskPoint);
            OurMessage = EncodePoint(pStar);
        }

        public PairingAes128GcmCipher? InitCipher(ReadOnlySpan<byte> theirMessage)
        {
            if (theirMessage.Length != 32)
                return null;

            if (!TryDecodePoint(theirMessage, out EdwardsPoint qStar))
                return null;

            EdwardsPoint peerMaskGenerator = _role == Role.Client ? PointN : PointM;
            EdwardsPoint peerMask = ScalarMult(peerMaskGenerator, _passwordScalar);
            EdwardsPoint qUnmasked = Subtract(qStar, peerMask);
            EdwardsPoint dhShared = ScalarMult(qUnmasked, _privateScalar);
            byte[] dhSharedEncoded = EncodePoint(dhShared);

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
            if (_role == Role.Client)
            {
                AppendLengthPrefixed(sha, _myName);
                AppendLengthPrefixed(sha, _theirName);
                AppendLengthPrefixed(sha, OurMessage);
                AppendLengthPrefixed(sha, theirMessage);
            }
            else
            {
                AppendLengthPrefixed(sha, _theirName);
                AppendLengthPrefixed(sha, _myName);
                AppendLengthPrefixed(sha, theirMessage);
                AppendLengthPrefixed(sha, OurMessage);
            }

            AppendLengthPrefixed(sha, dhSharedEncoded);
            AppendLengthPrefixed(sha, _passwordHash);

            byte[] keyMaterial = sha.GetHashAndReset();
            return new PairingAes128GcmCipher(keyMaterial);
        }

        private static void AppendLengthPrefixed(IncrementalHash sha, ReadOnlySpan<byte> data)
        {
            Span<byte> lenLe = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(lenLe, (ulong)data.Length);
            sha.AppendData(lenLe);
            sha.AppendData(data);
        }
    }

    public sealed class PairingAes128GcmCipher : IDisposable
    {
        private const int TagSize = 16;
        private const int NonceSize = 12;

        private readonly AesGcm _aesGcm;
        private ulong _encSeq;
        private ulong _decSeq;

        public PairingAes128GcmCipher(ReadOnlySpan<byte> keyMaterial)
        {
            byte[] aesKey = new byte[16];
            HKDF.DeriveKey(
                HashAlgorithmName.SHA256,
                keyMaterial,
                aesKey,
                ReadOnlySpan<byte>.Empty,
                AesGcmHkdfInfo);
            _aesGcm = new AesGcm(aesKey, TagSize);
        }

        public byte[] Encrypt(ReadOnlySpan<byte> plaintext)
        {
            Span<byte> nonce = stackalloc byte[NonceSize];
            nonce.Clear();
            BinaryPrimitives.WriteUInt64LittleEndian(nonce, _encSeq);

            byte[] output = new byte[plaintext.Length + TagSize];
            Span<byte> ciphertext = output.AsSpan(0, plaintext.Length);
            Span<byte> tag = output.AsSpan(plaintext.Length, TagSize);
            _aesGcm.Encrypt(nonce, plaintext, ciphertext, tag);
            _encSeq++;
            return output;
        }

        public byte[]? Decrypt(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < TagSize)
                return null;

            Span<byte> nonce = stackalloc byte[NonceSize];
            nonce.Clear();
            BinaryPrimitives.WriteUInt64LittleEndian(nonce, _decSeq);

            int plainLen = payload.Length - TagSize;
            byte[] plaintext = new byte[plainLen];
            ReadOnlySpan<byte> ciphertext = payload[..plainLen];
            ReadOnlySpan<byte> tag = payload[plainLen..];

            try
            {
                _aesGcm.Decrypt(nonce, ciphertext, tag, plaintext);
                _decSeq++;
                return plaintext;
            }
            catch (CryptographicException)
            {
                return null;
            }
        }

        public void Dispose() => _aesGcm.Dispose();
    }

    private static BigInteger Mod(BigInteger value)
    {
        BigInteger r = value % P;
        return r.Sign < 0 ? r + P : r;
    }

    private static BigInteger ModInverse(BigInteger value, BigInteger modulus)
    {
        return BigInteger.ModPow(Mod(value), modulus - 2, modulus);
    }

    private static BigInteger FromLittleEndianUnsigned(ReadOnlySpan<byte> bytes)
    {
        return new BigInteger(bytes, isUnsigned: true, isBigEndian: false);
    }

    private static byte[] ToLittleEndian32(BigInteger value)
    {
        byte[] result = new byte[32];
        value.TryWriteBytes(result, out _, isUnsigned: true, isBigEndian: false);
        return result;
    }

    private static EdwardsPoint DecodePointChecked(ReadOnlySpan<byte> encoded)
    {
        if (!TryDecodePoint(encoded, out EdwardsPoint pt))
            throw new InvalidOperationException("Invalid constant Ed25519 curve point.");
        return pt;
    }

    public static bool TryDecodePoint(ReadOnlySpan<byte> encoded, out EdwardsPoint point)
    {
        point = EdwardsPoint.Identity;
        if (encoded.Length != 32)
            return false;

        Span<byte> yBytes = stackalloc byte[32];
        encoded.CopyTo(yBytes);
        int xSign = (yBytes[31] >> 7) & 1;
        yBytes[31] &= 0x7F;

        BigInteger y = FromLittleEndianUnsigned(yBytes);
        if (y >= P)
            return false;

        BigInteger y2 = Mod(y * y);
        BigInteger u = Mod(y2 - 1);
        BigInteger v = Mod(D * y2 + 1);
        BigInteger v3 = Mod(v * v * v);
        BigInteger v7 = Mod(v3 * v3 * v);
        BigInteger uv7 = Mod(u * v7);
        BigInteger x = Mod(u * v3 * BigInteger.ModPow(uv7, (P - 5) >> 3, P));

        BigInteger vx2 = Mod(v * x * x);
        if (vx2 != u)
        {
            if (vx2 == Mod(-u))
            {
                x = Mod(x * SqrtM1);
            }
            else
            {
                return false;
            }
        }

        if (x.IsZero && xSign == 1)
            return false;

        if ((x.IsEven ? 0 : 1) != xSign)
            x = Mod(-x);

        point = new EdwardsPoint(x, y, BigInteger.One, Mod(x * y));
        return true;
    }

    public static byte[] EncodePoint(EdwardsPoint point)
    {
        BigInteger invZ = ModInverse(point.Z, P);
        BigInteger x = Mod(point.X * invZ);
        BigInteger y = Mod(point.Y * invZ);

        byte[] encoded = ToLittleEndian32(y);
        if (!x.IsEven)
            encoded[31] |= 0x80;
        return encoded;
    }

    private static EdwardsPoint Negate(EdwardsPoint p)
    {
        return new EdwardsPoint(Mod(-p.X), p.Y, p.Z, Mod(-p.T));
    }

    private static EdwardsPoint Add(EdwardsPoint p, EdwardsPoint q)
    {
        BigInteger a = Mod((p.Y - p.X) * (q.Y - q.X));
        BigInteger b = Mod((p.Y + p.X) * (q.Y + q.X));
        BigInteger c = Mod(p.T * D2 * q.T);
        BigInteger d = Mod(2 * p.Z * q.Z);
        BigInteger e = Mod(b - a);
        BigInteger f = Mod(d - c);
        BigInteger g = Mod(d + c);
        BigInteger h = Mod(b + a);

        return new EdwardsPoint(
            Mod(e * f),
            Mod(g * h),
            Mod(f * g),
            Mod(e * h));
    }

    private static EdwardsPoint Subtract(EdwardsPoint p, EdwardsPoint q)
    {
        return Add(p, Negate(q));
    }

    private static EdwardsPoint Double(EdwardsPoint p)
    {
        BigInteger a = Mod(p.X * p.X);
        BigInteger b = Mod(p.Y * p.Y);
        BigInteger c = Mod(2 * p.Z * p.Z);
        BigInteger d = Mod(-a);
        BigInteger e = Mod(Mod((p.X + p.Y) * (p.X + p.Y)) - a - b);
        BigInteger g = Mod(d + b);
        BigInteger f = Mod(g - c);
        BigInteger h = Mod(d - b);

        return new EdwardsPoint(
            Mod(e * f),
            Mod(g * h),
            Mod(f * g),
            Mod(e * h));
    }

    private static EdwardsPoint ScalarMult(EdwardsPoint point, BigInteger scalar)
    {
        EdwardsPoint result = EdwardsPoint.Identity;
        EdwardsPoint current = point;
        BigInteger k = scalar;

        while (k > 0)
        {
            if (!k.IsEven)
                result = Add(result, current);
            current = Double(current);
            k >>= 1;
        }

        return result;
    }
}

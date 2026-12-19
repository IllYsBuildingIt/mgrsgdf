using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Android.Content;
using Android.Security.Keystore;
using Java.Net;
using Java.Security;
using Java.Security.Spec;
using Javax.Crypto;
using Javax.Crypto.Spec;
using Javax.Net.Ssl;
using JavaCipherMode = Javax.Crypto.CipherMode;
using SysX509Certificate2 = System.Security.Cryptography.X509Certificates.X509Certificate2;

namespace MGRSGDF.Adb;

/// <summary>
/// Generates, persists, and exposes MGRSGDF's 2048-bit RSA ADB keypair,
/// Android 524-byte ADB public key, and Conscrypt TLS 1.3 SSLContext.
/// </summary>
public sealed class AdbKeyManager
{
    private const string PrefsName = "mgrsgdf_adb_keys";
    private const string EncryptedKeyPref = "adbkey_pkcs8_enc";
    private const string FallbackKeyPref = "adbkey_pkcs8_plain";
    private const string PairedFlagPref = "adb_paired";
    private const string KeystoreAlias = "mgrsgdf_adb_aes_key";
    private const int AdbModulusBytes = 256;
    private const int AdbModulusWords = AdbModulusBytes / 4;
    private const int AdbPublicKeyStructSize = 524;

    private static readonly byte[] KeystoreAad = Encoding.ASCII.GetBytes("adbkey\0\0\0\0\0\0\0\0\0\0");

    // PKCS#1 DigestInfo prefix for SHA-1 used by legacy ADB A_AUTH signing.
    private static readonly byte[] LegacyAuthSha1Padding =
    {
        0x00, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00,
        0x30, 0x21, 0x30, 0x09, 0x06, 0x05, 0x2B, 0x0E, 0x03, 0x02, 0x1A, 0x05, 0x00,
        0x04, 0x14
    };

    private readonly Context _context;
    private readonly object _lock = new();

    private byte[]? _pkcs8PrivateKey;
    private byte[]? _adbPublicKey;
    private byte[]? _certificateDer;
    private IPrivateKey? _javaPrivateKey;

    public AdbKeyManager(Context context)
    {
        _context = context.ApplicationContext ?? context;
    }

    public bool HasStoredKey()
    {
        ISharedPreferences? prefs = _context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        return prefs != null && (prefs.Contains(EncryptedKeyPref) || prefs.Contains(FallbackKeyPref));
    }

    public bool IsMarkedPaired()
    {
        ISharedPreferences? prefs = _context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        return prefs?.GetBoolean(PairedFlagPref, false) ?? false;
    }

    public void MarkPaired(bool paired)
    {
        ISharedPreferences? prefs = _context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        prefs?.Edit()?.PutBoolean(PairedFlagPref, paired)?.Apply();
    }

    public void ResetKeys()
    {
        lock (_lock)
        {
            _pkcs8PrivateKey = null;
            _adbPublicKey = null;
            _certificateDer = null;
            _javaPrivateKey = null;

            ISharedPreferences? prefs = _context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
            prefs?.Edit()?.Clear()?.Apply();
        }
    }

    public byte[] GetAdbPublicKey()
    {
        EnsureLoaded();
        return _adbPublicKey!;
    }

    public SSLContext CreateConscryptSslContext()
    {
        EnsureLoaded();
        return AdbTlsBridge.CreateSslContext(_context, _pkcs8PrivateKey!, _certificateDer!);
    }

    public SSLSocket StartTls(SSLContext sslContext, Socket rawSocket, string host, int port, int timeoutMillis)
        => AdbTlsBridge.StartTls(_context, sslContext, rawSocket, host, port, timeoutMillis);

    public byte[]? ExportKeyingMaterial(SSLSocket socket, string label, byte[]? keyingMaterialContext, int length)
        => AdbTlsBridge.ExportKeyingMaterial(_context, socket, label, keyingMaterialContext, length);

    public byte[] SignLegacyAuthToken(byte[] token)
    {
        EnsureLoaded();

        Cipher? cipher = Cipher.GetInstance("RSA/ECB/NoPadding");
        if (cipher == null)
            throw new InvalidOperationException("RSA/ECB/NoPadding cipher unavailable.");

        cipher.Init(JavaCipherMode.EncryptMode, _javaPrivateKey);
        cipher.Update(LegacyAuthSha1Padding);
        return cipher.DoFinal(token) ?? throw new InvalidOperationException("Legacy ADB RSA signing failed.");
    }

    private void EnsureLoaded()
    {
        lock (_lock)
        {
            if (_pkcs8PrivateKey != null && _adbPublicKey != null && _certificateDer != null && _javaPrivateKey != null)
                return;

            byte[] pkcs8 = LoadOrCreatePrivateKey();
            using var rsa = RSA.Create();
            rsa.ImportPkcs8PrivateKey(pkcs8, out _);

            _pkcs8PrivateKey = pkcs8;
            _adbPublicKey = EncodeAdbPublicKey(rsa, "mgrsgdf@android");

            var certRequest = new CertificateRequest(
                "CN=00",
                rsa,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            using SysX509Certificate2 dotnetCert = certRequest.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1),
                new DateTimeOffset(2048, 1, 1, 0, 0, 0, TimeSpan.Zero));
            _certificateDer = dotnetCert.RawData;

            KeyFactory? keyFactory = KeyFactory.GetInstance("RSA");
            _javaPrivateKey = keyFactory?.GeneratePrivate(new PKCS8EncodedKeySpec(pkcs8))
                ?? throw new InvalidOperationException("Unable to construct RSA PrivateKey for ADB TLS.");
        }
    }

    private byte[] LoadOrCreatePrivateKey()
    {
        ISharedPreferences? prefs = _context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        if (prefs != null)
        {
            string? encB64 = prefs.GetString(EncryptedKeyPref, null);
            if (!string.IsNullOrWhiteSpace(encB64))
            {
                try
                {
                    byte[] encrypted = Convert.FromBase64String(encB64);
                    byte[]? decrypted = DecryptWithKeystore(encrypted);
                    if (decrypted != null && decrypted.Length > 0)
                        return decrypted;
                }
                catch (Exception)
                {
                    // Keystore key invalidated (e.g., lockscreen change); fall through to regenerate.
                }
            }

            string? plainB64 = prefs.GetString(FallbackKeyPref, null);
            if (!string.IsNullOrWhiteSpace(plainB64))
            {
                try
                {
                    return Convert.FromBase64String(plainB64);
                }
                catch (FormatException)
                {
                    // Corrupted pref; regenerate cleanly.
                }
            }
        }

        using var rsa = RSA.Create(2048);
        byte[] pkcs8 = rsa.ExportPkcs8PrivateKey();

        if (prefs != null)
        {
            try
            {
                byte[] encrypted = EncryptWithKeystore(pkcs8);
                prefs.Edit()
                    ?.PutString(EncryptedKeyPref, Convert.ToBase64String(encrypted))
                    ?.Remove(FallbackKeyPref)
                    ?.Apply();
            }
            catch (Exception)
            {
                prefs.Edit()
                    ?.PutString(FallbackKeyPref, Convert.ToBase64String(pkcs8))
                    ?.Remove(EncryptedKeyPref)
                    ?.Apply();
            }
        }

        return pkcs8;
    }

    private static IKey GetOrCreateKeystoreAesKey()
    {
        KeyStore? ks = KeyStore.GetInstance("AndroidKeyStore");
        if (ks == null)
            throw new InvalidOperationException("AndroidKeyStore unavailable.");

        ks.Load(null);
        IKey? existing = ks.GetKey(KeystoreAlias, null);
        if (existing != null)
            return existing;

        var spec = new KeyGenParameterSpec.Builder(
                KeystoreAlias,
                KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm)
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone)
            .SetKeySize(256)
            .Build();

        KeyGenerator? keyGenerator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, "AndroidKeyStore");
        if (keyGenerator == null)
            throw new InvalidOperationException("AndroidKeyStore AES KeyGenerator unavailable.");

        keyGenerator.Init(spec);
        return keyGenerator.GenerateKey() ?? throw new InvalidOperationException("Failed to generate KeyStore key.");
    }

    private static byte[] EncryptWithKeystore(byte[] plaintext)
    {
        IKey key = GetOrCreateKeystoreAesKey();
        Cipher cipher = Cipher.GetInstance("AES/GCM/NoPadding")
            ?? throw new InvalidOperationException("AES/GCM/NoPadding unavailable.");

        cipher.Init(JavaCipherMode.EncryptMode, key);
        cipher.UpdateAAD(KeystoreAad);
        byte[] body = cipher.DoFinal(plaintext) ?? throw new InvalidOperationException("AES-GCM encryption failed.");
        byte[] iv = cipher.GetIV() ?? throw new InvalidOperationException("AES-GCM IV missing.");

        byte[] output = new byte[12 + body.Length];
        Buffer.BlockCopy(iv, 0, output, 0, 12);
        Buffer.BlockCopy(body, 0, output, 12, body.Length);
        return output;
    }

    private static byte[]? DecryptWithKeystore(byte[] blob)
    {
        if (blob.Length <= 28)
            return null;

        IKey key = GetOrCreateKeystoreAesKey();
        Cipher cipher = Cipher.GetInstance("AES/GCM/NoPadding")
            ?? throw new InvalidOperationException("AES/GCM/NoPadding unavailable.");

        var spec = new GCMParameterSpec(128, blob, 0, 12);
        cipher.Init(JavaCipherMode.DecryptMode, key, spec);
        cipher.UpdateAAD(KeystoreAad);
        return cipher.DoFinal(blob, 12, blob.Length - 12);
    }

    /// <summary>
    /// Encodes a 2048-bit RSA public key in AOSP's 524-byte little-endian RSAPublicKey struct + Base64 + " name\0".
    /// </summary>
    public static byte[] EncodeAdbPublicKey(RSA rsa, string name)
    {
        RSAParameters parameters = rsa.ExportParameters(false);
        BigInteger modulus = new(parameters.Modulus!, isUnsigned: true, isBigEndian: true);
        BigInteger exponent = new(parameters.Exponent!, isUnsigned: true, isBigEndian: true);

        BigInteger r32 = BigInteger.One << 32;
        BigInteger modLow32 = modulus % r32;
        BigInteger inv = ModInverse(modLow32, r32);
        uint n0inv = unchecked((uint)(r32 - inv));

        BigInteger r = BigInteger.One << (AdbModulusBytes * 8);
        BigInteger rr = BigInteger.ModPow(r, 2, modulus);

        Span<byte> structBytes = stackalloc byte[AdbPublicKeyStructSize];
        BinaryPrimitives.WriteUInt32LittleEndian(structBytes[0..4], AdbModulusWords);
        BinaryPrimitives.WriteUInt32LittleEndian(structBytes[4..8], n0inv);
        WriteLittleEndianWords(modulus, structBytes.Slice(8, AdbModulusBytes));
        WriteLittleEndianWords(rr, structBytes.Slice(8 + AdbModulusBytes, AdbModulusBytes));
        BinaryPrimitives.WriteUInt32LittleEndian(structBytes.Slice(8 + AdbModulusBytes * 2, 4), (uint)exponent);

        string base64 = Convert.ToBase64String(structBytes);
        return Encoding.ASCII.GetBytes($"{base64} {name}\0");
    }

    private static void WriteLittleEndianWords(BigInteger value, Span<byte> destination)
    {
        destination.Clear();
        BigInteger tmp = value;
        BigInteger mask32 = (BigInteger.One << 32) - 1;
        for (int i = 0; i < AdbModulusWords; i++)
        {
            uint word = (uint)(tmp & mask32);
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(i * 4, 4), word);
            tmp >>= 32;
        }
    }

    private static BigInteger ModInverse(BigInteger a, BigInteger m)
    {
        BigInteger m0 = m;
        BigInteger y = 0;
        BigInteger x = 1;
        a %= m;

        while (a > 1)
        {
            BigInteger q = a / m;
            (a, m) = (m, a % m);
            (x, y) = (y, x - q * y);
        }

        return x < 0 ? x + m0 : x;
    }

}

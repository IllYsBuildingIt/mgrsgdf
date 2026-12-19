package com.mgrsgdf.app.adb;

import java.io.ByteArrayInputStream;
import java.net.Socket;
import java.security.KeyFactory;
import java.security.Principal;
import java.security.PrivateKey;
import java.security.Provider;
import java.security.SecureRandom;
import java.security.cert.CertificateFactory;
import java.security.cert.X509Certificate;
import java.security.spec.PKCS8EncodedKeySpec;

import javax.net.ssl.KeyManager;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLEngine;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;
import javax.net.ssl.TrustManager;
import javax.net.ssl.X509ExtendedKeyManager;
import javax.net.ssl.X509ExtendedTrustManager;

import org.conscrypt.Conscrypt;

/**
 * Pure-Java Conscrypt / TLS entry point for MGRSGDF's self-contained ADB engine.
 *
 * <p>All Conscrypt provider lookups, SSLContext initialization, key/trust managers, socket
 * wrapping, and the TLS handshake happen here inside the application ClassLoader. The managed
 * side only calls these static helpers, so no JNIEnv.FindClass / DeleteLocalRef is involved and
 * no managed KeyManager or TrustManager callbacks run while ART owns the TLS socket.</p>
 */
public final class AdbTlsHelper {
    private static final String KEY_ALIAS = "mgrsgdf_adb";

    private AdbTlsHelper() {
    }

    /**
     * Builds a Conscrypt-backed TLS 1.3 SSLContext for the ADB pairing/connect handshake.
     */
    public static SSLContext createSslContext(byte[] pkcs8PrivateKey, byte[] certificateDer)
            throws Exception {
        if (pkcs8PrivateKey == null || pkcs8PrivateKey.length == 0) {
            throw new IllegalArgumentException("ADB private key is missing.");
        }
        if (certificateDer == null || certificateDer.length == 0) {
            throw new IllegalArgumentException("ADB certificate is missing.");
        }

        PrivateKey privateKey = KeyFactory.getInstance("RSA")
                .generatePrivate(new PKCS8EncodedKeySpec(pkcs8PrivateKey));
        X509Certificate certificate = (X509Certificate) CertificateFactory.getInstance("X.509")
                .generateCertificate(new ByteArrayInputStream(certificateDer));

        Provider provider = Conscrypt.newProvider();
        SSLContext sslContext = SSLContext.getInstance("TLSv1.3", provider);
        sslContext.init(
                new KeyManager[] { new AdbExtendedKeyManager(certificate, privateKey) },
                new TrustManager[] { new TrustAllExtendedTrustManager() },
                new SecureRandom());
        return sslContext;
    }

    /**
     * Wraps an already-connected socket and runs the TLS 1.3 client handshake.
     */
    public static SSLSocket startTls(
            SSLContext sslContext,
            Socket rawSocket,
            String host,
            int port,
            int socketTimeoutMillis) throws Exception {
        if (sslContext == null) {
            throw new IllegalArgumentException("TLS SSLContext is missing.");
        }
        if (rawSocket == null) {
            throw new IllegalArgumentException("Raw socket is missing.");
        }

        SSLSocketFactory factory = sslContext.getSocketFactory();
        if (factory == null) {
            throw new IllegalStateException("Conscrypt SSLSocketFactory unavailable.");
        }

        SSLSocket tlsSocket = (SSLSocket) factory.createSocket(rawSocket, host, port, true);
        if (tlsSocket == null) {
            throw new IllegalStateException("Failed to create Conscrypt SSLSocket.");
        }

        tlsSocket.setSoTimeout(socketTimeoutMillis);
        tlsSocket.startHandshake();
        return tlsSocket;
    }

    /**
     * Exports RFC 5705 keying material from the completed TLS handshake.
     */
    public static byte[] exportKeyingMaterial(
            SSLSocket socket,
            String label,
            byte[] context,
            int length) throws Exception {
        if (socket == null) {
            throw new IllegalArgumentException("TLS socket is missing.");
        }
        return Conscrypt.exportKeyingMaterial(socket, label, context, length);
    }

    private static final class AdbExtendedKeyManager extends X509ExtendedKeyManager {
        private final X509Certificate certificate;
        private final PrivateKey privateKey;

        AdbExtendedKeyManager(X509Certificate certificate, PrivateKey privateKey) {
            this.certificate = certificate;
            this.privateKey = privateKey;
        }

        @Override
        public String[] getClientAliases(String keyType, Principal[] issuers) {
            return "RSA".equalsIgnoreCase(keyType) ? new String[] { KEY_ALIAS } : null;
        }

        @Override
        public String chooseClientAlias(String[] keyTypes, Principal[] issuers, Socket socket) {
            if (keyTypes == null) {
                return null;
            }
            for (String keyType : keyTypes) {
                if ("RSA".equalsIgnoreCase(keyType)) {
                    return KEY_ALIAS;
                }
            }
            return null;
        }

        @Override
        public String[] getServerAliases(String keyType, Principal[] issuers) {
            return null;
        }

        @Override
        public String chooseServerAlias(String keyType, Principal[] issuers, Socket socket) {
            return null;
        }

        @Override
        public X509Certificate[] getCertificateChain(String alias) {
            return KEY_ALIAS.equals(alias) ? new X509Certificate[] { certificate } : null;
        }

        @Override
        public PrivateKey getPrivateKey(String alias) {
            return KEY_ALIAS.equals(alias) ? privateKey : null;
        }

        @Override
        public String chooseEngineClientAlias(String[] keyTypes, Principal[] issuers, SSLEngine engine) {
            return chooseClientAlias(keyTypes, issuers, null);
        }

        @Override
        public String chooseEngineServerAlias(String keyType, Principal[] issuers, SSLEngine engine) {
            return null;
        }
    }

    private static final class TrustAllExtendedTrustManager extends X509ExtendedTrustManager {
        @Override
        public void checkClientTrusted(X509Certificate[] chain, String authType) {
        }

        @Override
        public void checkClientTrusted(X509Certificate[] chain, String authType, Socket socket) {
        }

        @Override
        public void checkClientTrusted(X509Certificate[] chain, String authType, SSLEngine engine) {
        }

        @Override
        public void checkServerTrusted(X509Certificate[] chain, String authType) {
        }

        @Override
        public void checkServerTrusted(X509Certificate[] chain, String authType, Socket socket) {
        }

        @Override
        public void checkServerTrusted(X509Certificate[] chain, String authType, SSLEngine engine) {
        }

        @Override
        public X509Certificate[] getAcceptedIssuers() {
            return new X509Certificate[0];
        }
    }
}

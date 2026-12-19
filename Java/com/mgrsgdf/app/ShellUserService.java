package com.mgrsgdf.app;

import android.content.Context;
import android.os.Binder;
import android.os.IBinder;
import android.os.Parcel;
import android.os.RemoteException;
import android.util.Log;

import java.io.ByteArrayOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.SecureRandom;

import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

import rikka.shizuku.ShizukuApiConstants;

/**
 * Privileged UID 2000 (shell) service executing commands via Runtime.getRuntime().exec(...).
 * Supports both:
 * 1) Standalone app_process daemon launched by MGRSGDF's built-in Wireless ADB engine over an
 *    authenticated loopback TCP socket (mutual HMAC handshake with a 256-bit token). Loopback
 *    TCP is used because SELinux blocks untrusted apps from connecting to shell-domain unix
 *    sockets, while TCP loopback is permitted.
 * 2) Direct Binder/AIDL hosting when invoked through Shizuku's optional fallback bridge.
 * Pure Java implementation avoids loading the .NET CLR inside app_process.
 */
public final class ShellUserService extends Binder {
    private static final String TAG = "MGRSGDF-Shell";
    private static final String DESCRIPTOR = "com.mgrsgdf.app.IShellUserService";
    private static final int TRANSACTION_RUN_COMMAND = IBinder.FIRST_CALL_TRANSACTION;
    private static final int TRANSACTION_DESTROY = IBinder.FIRST_CALL_TRANSACTION + 1;

    private static final byte OP_PING = 1;
    private static final byte OP_EXEC = 2;
    private static final byte OP_SHUTDOWN = 3;

    private static final int NONCE_LENGTH = 32;
    private static final int MAC_LENGTH = 32;
    private static final SecureRandom RANDOM = new SecureRandom();

    public ShellUserService() {
    }

    public ShellUserService(Context context) {
        // Constructor overload supported by Shizuku UserService loader.
    }

    public static void main(String[] args) {
        int port = -1;
        String token = null;

        for (String arg : args) {
            if (arg.startsWith("--port=")) {
                try {
                    port = Integer.parseInt(arg.substring("--port=".length()));
                } catch (NumberFormatException ignored) {
                    port = -1;
                }
            } else if (arg.startsWith("--token=")) {
                token = arg.substring("--token=".length());
            }
        }

        if (port <= 0 || port > 65535 || token == null || token.isEmpty()) {
            Log.e(TAG, "missing --port or --token argument");
            System.err.println("MGRSGDF ShellUserService: missing --port or --token argument.");
            System.exit(2);
            return;
        }

        Log.i(TAG, "starting port=" + port + " myUid=" + android.os.Process.myUid());
        ShellUserService service = new ShellUserService();
        try {
            runDaemon(service, port, token.getBytes(StandardCharsets.UTF_8));
        } catch (Throwable t) {
            Log.e(TAG, "daemon crashed: " + t.getClass().getName() + ": " + t.getMessage(), t);
            throw t;
        }
    }

    private static void runDaemon(ShellUserService service, int port, byte[] key) {
        ServerSocket server = null;
        try {
            server = new ServerSocket();
            server.setReuseAddress(true);
            // Bind IPv4 loopback explicitly: InetAddress.getLoopbackAddress() may return ::1,
            // while the app connects to 127.0.0.1.
            server.bind(new InetSocketAddress(InetAddress.getByName("127.0.0.1"), port), 50);
            Log.i(TAG, "listening on 127.0.0.1:" + port);

            boolean running = true;
            while (running) {
                Socket client = null;
                try {
                    client = server.accept();
                    client.setSoTimeout(30000);
                    client.setTcpNoDelay(true);

                    DataInputStream in = new DataInputStream(client.getInputStream());
                    DataOutputStream out = new DataOutputStream(client.getOutputStream());

                    if (!authenticate(in, out, key)) {
                        Log.d(TAG, "client failed handshake");
                        continue;
                    }

                    byte op = in.readByte();
                    if (op == OP_PING) {
                        out.writeInt(android.os.Process.myUid());
                        out.flush();
                    } else if (op == OP_EXEC) {
                        int cmdLen = in.readInt();
                        if (cmdLen <= 0 || cmdLen > 65536) {
                            writeString(out, "-1");
                            writeString(out, "");
                            writeString(out, "Invalid command length.");
                        } else {
                            byte[] cmdBytes = new byte[cmdLen];
                            in.readFully(cmdBytes);
                            String command = new String(cmdBytes, StandardCharsets.UTF_8);
                            String[] result = service.runCommand(command);
                            writeString(out, result[0]);
                            writeString(out, result[1]);
                            writeString(out, result[2]);
                        }
                        out.flush();
                    } else if (op == OP_SHUTDOWN) {
                        out.writeInt(0);
                        out.flush();
                        running = false;
                    }
                } catch (Throwable ignored) {
                    // Keep daemon alive across malformed or transient client disconnects.
                    Log.d(TAG, "client rejected/failed: " + ignored.getClass().getSimpleName() + ": " + ignored.getMessage());
                } finally {
                    if (client != null) {
                        try {
                            client.close();
                        } catch (IOException ignored) {
                        }
                    }
                }
            }
        } catch (IOException ex) {
            Log.e(TAG, "socket failure: " + ex.getMessage(), ex);
            System.err.println("MGRSGDF ShellUserService socket failure: " + ex.getMessage());
            System.exit(1);
        } finally {
            if (server != null) {
                try {
                    server.close();
                } catch (IOException ignored) {
                }
            }
        }
        System.exit(0);
    }

    /**
     * Mutual authentication without transmitting the shared key. The daemon proves knowledge of
     * the token to the client, then the client proves it to the daemon.
     */
    private static boolean authenticate(DataInputStream in, DataOutputStream out, byte[] key)
            throws IOException {
        byte[] clientNonce = new byte[NONCE_LENGTH];
        in.readFully(clientNonce);

        byte[] serverNonce = new byte[NONCE_LENGTH];
        RANDOM.nextBytes(serverNonce);

        byte[] serverMac = hmac(key, (byte) 'S', clientNonce, serverNonce);
        out.write(serverNonce);
        out.write(serverMac);
        out.flush();

        byte[] expectedClientMac = hmac(key, (byte) 'C', clientNonce, serverNonce);
        byte[] clientMac = new byte[MAC_LENGTH];
        in.readFully(clientMac);
        return MessageDigest.isEqual(expectedClientMac, clientMac);
    }

    private static byte[] hmac(byte[] key, byte label, byte[] first, byte[] second)
            throws IOException {
        try {
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(key, "HmacSHA256"));
            mac.update(label);
            mac.update(first);
            mac.update(second);
            return mac.doFinal();
        } catch (GeneralSecurityException ex) {
            throw new IOException("HMAC failure: " + ex.getMessage(), ex);
        }
    }

    private static void writeString(DataOutputStream out, String value) throws IOException {
        byte[] bytes = (value != null ? value : "").getBytes(StandardCharsets.UTF_8);
        out.writeInt(bytes.length);
        out.write(bytes);
    }

    @Override
    protected boolean onTransact(int code, Parcel data, Parcel reply, int flags) throws RemoteException {
        switch (code) {
            case INTERFACE_TRANSACTION:
                if (reply != null) {
                    reply.writeString(DESCRIPTOR);
                }
                return true;

            case TRANSACTION_RUN_COMMAND: {
                data.enforceInterface(DESCRIPTOR);
                String command = data.readString();
                String[] result = runCommand(command);
                if (reply != null) {
                    reply.writeNoException();
                    reply.writeStringArray(result);
                }
                return true;
            }

            case TRANSACTION_DESTROY: {
                data.enforceInterface(DESCRIPTOR);
                if (reply != null) {
                    reply.writeNoException();
                }
                destroy();
                return true;
            }

            case ShizukuApiConstants.USER_SERVICE_TRANSACTION_destroy: {
                if (reply != null) {
                    reply.writeNoException();
                }
                destroy();
                return true;
            }

            default:
                return super.onTransact(code, data, reply, flags);
        }
    }

    public String[] runCommand(String command) {
        if (command == null || command.trim().isEmpty()) {
            return new String[]{"-1", "", "Shell command cannot be empty."};
        }

        Process process = null;
        try {
            process = Runtime.getRuntime().exec(new String[]{"sh", "-c", command});

            final InputStream stdoutStream = process.getInputStream();
            final InputStream stderrStream = process.getErrorStream();
            final String[] stderrHolder = new String[]{""};
            final IOException[] stderrError = new IOException[1];

            Thread stderrThread = new Thread(() -> {
                try {
                    stderrHolder[0] = readAllUtf8(stderrStream);
                } catch (IOException ex) {
                    stderrError[0] = ex;
                }
            }, "MGRSGDF-stderr");
            stderrThread.start();

            String stdout = readAllUtf8(stdoutStream);
            stderrThread.join();

            int exitCode = process.waitFor();
            String stderr = stderrHolder[0];
            if (stderrError[0] != null && stderr.isEmpty()) {
                stderr = stderrError[0].getMessage() != null ? stderrError[0].getMessage() : "";
            }

            return new String[]{Integer.toString(exitCode), stdout, stderr};
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();
            return new String[]{"-1", "", "Command interrupted: " + ex.getMessage()};
        } catch (Exception ex) {
            String message = ex.getMessage() != null ? ex.getMessage() : ex.getClass().getSimpleName();
            return new String[]{"-1", "", message};
        } finally {
            if (process != null) {
                process.destroy();
            }
        }
    }

    public void destroy() {
        System.exit(0);
    }

    private static String readAllUtf8(InputStream stream) throws IOException {
        ByteArrayOutputStream buffer = new ByteArrayOutputStream();
        byte[] chunk = new byte[4096];
        int read;
        while ((read = stream.read(chunk)) != -1) {
            buffer.write(chunk, 0, read);
        }
        return buffer.toString(StandardCharsets.UTF_8.name());
    }
}

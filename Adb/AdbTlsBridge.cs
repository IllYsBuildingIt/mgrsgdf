using Android.Content;
using Android.Runtime;
using Javax.Net.Ssl;

namespace MGRSGDF.Adb;

/// <summary>
/// Managed entry point for <c>com.mgrsgdf.app.adb.AdbTlsHelper</c>.
///
/// Every Conscrypt / TLS operation (provider creation, SSLContext key &amp; trust managers,
/// socket wrapping, and the handshake itself) lives in pure Java. This bridge resolves the
/// helper through the application <see cref="Java.Lang.ClassLoader"/> instead of a raw FindClass
/// lookup, which avoids the thread-pool class-loader lookup that previously crashed ART.
/// </summary>
internal static class AdbTlsBridge
{
    private const string HelperClassName = "com.mgrsgdf.app.adb.AdbTlsHelper";

    private const string CreateSslContextSignature = "([B[B)Ljavax/net/ssl/SSLContext;";
    private const string StartTlsSignature =
        "(Ljavax/net/ssl/SSLContext;Ljava/net/Socket;Ljava/lang/String;II)Ljavax/net/ssl/SSLSocket;";
    private const string ExportKeyingMaterialSignature =
        "(Ljavax/net/ssl/SSLSocket;Ljava/lang/String;[BI)[B";

    private static readonly object ClassGate = new();
    private static Java.Lang.Class? _helperClass;

    public static SSLContext CreateSslContext(
        Context context,
        byte[] pkcs8PrivateKey,
        byte[] certificateDer)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(pkcs8PrivateKey);
        ArgumentNullException.ThrowIfNull(certificateDer);

        Java.Lang.Class helper = GetHelperClass(context);
        using Java.Lang.Object keyArray = NewJavaByteArray(pkcs8PrivateKey);
        using Java.Lang.Object certificateArray = NewJavaByteArray(certificateDer);

        IntPtr result = CallStaticObjectMethod(
            helper,
            "createSslContext",
            CreateSslContextSignature,
            new JValue(keyArray),
            new JValue(certificateArray));

        return Java.Lang.Object.GetObject<SSLContext>(result, JniHandleOwnership.TransferLocalRef)
            ?? throw new InvalidOperationException("Java ADB TLS helper returned a null SSLContext.");
    }

    public static SSLSocket StartTls(
        Context context,
        SSLContext sslContext,
        Java.Net.Socket rawSocket,
        string host,
        int port,
        int timeoutMillis)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sslContext);
        ArgumentNullException.ThrowIfNull(rawSocket);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        Java.Lang.Class helper = GetHelperClass(context);
        using var javaHost = new Java.Lang.String(host);

        IntPtr result = CallStaticObjectMethod(
            helper,
            "startTls",
            StartTlsSignature,
            new JValue(sslContext),
            new JValue(rawSocket),
            new JValue(javaHost),
            new JValue(port),
            new JValue(timeoutMillis));

        return Java.Lang.Object.GetObject<SSLSocket>(result, JniHandleOwnership.TransferLocalRef)
            ?? throw new InvalidOperationException("Java ADB TLS helper returned a null SSLSocket.");
    }

    public static byte[]? ExportKeyingMaterial(
        Context context,
        SSLSocket socket,
        string label,
        byte[]? keyingMaterialContext,
        int length)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(label);

        Java.Lang.Class helper = GetHelperClass(context);
        using var javaLabel = new Java.Lang.String(label);
        using Java.Lang.Object? contextArray = keyingMaterialContext == null
            ? null
            : NewJavaByteArray(keyingMaterialContext);

        JValue contextValue = contextArray == null ? JValue.Zero : new JValue(contextArray);

        IntPtr result = CallStaticObjectMethod(
            helper,
            "exportKeyingMaterial",
            ExportKeyingMaterialSignature,
            new JValue(socket),
            new JValue(javaLabel),
            contextValue,
            new JValue(length));

        using Java.Lang.Object? array =
            Java.Lang.Object.GetObject<Java.Lang.Object>(result, JniHandleOwnership.TransferLocalRef);

        return array == null ? null : JNIEnv.GetArray<byte>(array.Handle);
    }

    private static Java.Lang.Class GetHelperClass(Context context)
    {
        lock (ClassGate)
        {
            if (_helperClass != null)
                return _helperClass;

            Java.Lang.ClassLoader? classLoader = context.ClassLoader;
            if (classLoader == null)
            {
                throw new InvalidOperationException(
                    $"Application ClassLoader is unavailable; cannot load {HelperClassName}.");
            }

            Java.Lang.Class? helper = Java.Lang.Class.ForName(HelperClassName, true, classLoader);
            if (helper == null)
            {
                throw new InvalidOperationException(
                    $"Java ADB TLS helper {HelperClassName} was not found in the application ClassLoader.");
            }

            _helperClass = helper;
            return helper;
        }
    }

    private static IntPtr CallStaticObjectMethod(
        Java.Lang.Class helper,
        string methodName,
        string signature,
        params JValue[] arguments)
    {
        IntPtr methodId = JNIEnv.GetStaticMethodID(helper.Handle, methodName, signature);
        if (methodId == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                $"Java ADB TLS helper method {methodName}{signature} was not found.");
        }

        return JNIEnv.CallStaticObjectMethod(helper.Handle, methodId, arguments);
    }

    private static Java.Lang.Object NewJavaByteArray(byte[] data)
    {
        IntPtr localArray = JNIEnv.NewArray(data);
        if (localArray == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                "Failed to allocate a Java byte array for the ADB TLS helper.");
        }

        return Java.Lang.Object.GetObject<Java.Lang.Object>(
                   localArray,
                   JniHandleOwnership.TransferLocalRef)
               ?? throw new InvalidOperationException(
                   "Failed to wrap a Java byte array for the ADB TLS helper.");
    }
}

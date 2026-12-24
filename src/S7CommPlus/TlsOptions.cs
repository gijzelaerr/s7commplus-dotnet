namespace S7CommPlus;

/// <summary>
/// TLS settings. As in s7commplus, without a CA and without a pinned fingerprint the PLC's
/// certificate is not verified (PLCs present self-signed certificates); pin it with
/// <see cref="PinnedFingerprint(string)"/> or verify it with <see cref="CaCertificates(string)"/>.
/// </summary>
/// <remarks>
/// TLS runs on BouncyCastle's TLS API inside the COTP data frames: .NET's <c>SslStream</c> cannot export
/// the RFC 5705/8446 keying material (<c>EXPERIMENTAL_OMS</c>) that the new password legitimation needs.
/// </remarks>
public sealed class TlsOptions {
    internal string? caCertificates;
    internal string? clientCertificate;
    internal string? clientKey;
    internal byte[]? pinnedFingerprint;

    /// <summary>
    /// PEM file of the CA certificates the PLC's certificate must chain to. The certificate must also name
    /// the host or IP address given to <c>Connect</c>; pin a certificate that does not.
    /// </summary>
    public TlsOptions CaCertificates(string pemPath) {
        caCertificates = pemPath;
        return this;
    }

    /// <summary>PEM client certificate (chain) and its unencrypted PEM private key (PKCS#8, PKCS#1 or SEC1).</summary>
    public TlsOptions ClientCertificate(string certificatePemPath, string keyPemPath) {
        clientCertificate = certificatePemPath;
        clientKey = keyPemPath;
        return this;
    }

    /// <summary>The SHA-256 fingerprint of the PLC's certificate as hex (<c>:</c>, <c>-</c> and spaces allowed).</summary>
    public TlsOptions PinnedFingerprint(string hex) {
        byte[]? digest = ByteWriter.Unhex(hex.JReplaceAll("[:\\-\\s]", ""));
        if (digest == null || digest.Length != 32) {
            throw new ArgumentException("A certificate fingerprint is 32 bytes of hex (SHA-256)");
        }
        pinnedFingerprint = digest;
        return this;
    }
}

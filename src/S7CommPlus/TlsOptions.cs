#nullable enable

using System.Security.Cryptography;

namespace S7CommPlus;

/// <summary>
/// Runs the session over TLS (S7-1200 from FW V4.3, S7-1500 from FW V2.9) and says how to check the PLC's
/// certificate. One of <see cref="CaCertificateFile"/>, <see cref="CertificateFingerprint"/> or
/// <see cref="AllowUntrustedCertificate"/> must be set.
/// </summary>
/// <remarks>
/// TLS runs on BouncyCastle inside the COTP data frames: .NET's <c>SslStream</c> cannot export the keying material
/// that the newer password legitimation needs.
/// </remarks>
public sealed class TlsOptions {
    private readonly string? certificateFingerprint;

    /// <summary>
    /// PEM file of the CA certificates the PLC's certificate must chain to. The certificate must also name the host or
    /// IP address of the client as a subject alternative name; give the fingerprint of a certificate that does not.
    /// </summary>
    public string? CaCertificateFile { get; init; }

    /// <summary>
    /// The SHA-256 fingerprint of the PLC's certificate, as 64 hexadecimal digits (<c>:</c>, <c>-</c> and spaces
    /// allowed). <see cref="S7CommPlusClient.CertificateFingerprint"/> gives the one the PLC presented.
    /// </summary>
    /// <exception cref="ArgumentException">The text is not 32 bytes of hexadecimal digits.</exception>
    public string? CertificateFingerprint {
        get => certificateFingerprint;
        init {
            certificateFingerprint = value;
            Pin = value == null ? null : ParseFingerprint(value);
        }
    }

    /// <summary>
    /// Accepts any certificate when neither a CA nor a fingerprint is given. The session is then encrypted, but
    /// someone on the network can pose as the PLC and read the password.
    /// </summary>
    public bool AllowUntrustedCertificate { get; init; }

    /// <summary>PEM file of the client's certificate, and any chain, for a PLC that asks for one.</summary>
    public string? ClientCertificateFile { get; init; }

    /// <summary>PEM file of the client certificate's unencrypted private key (PKCS#8, PKCS#1 or SEC1).</summary>
    public string? ClientKeyFile { get; init; }

    internal byte[]? Pin { get; private init; }

    private static byte[] ParseFingerprint(string text) {
        byte[]? digest = ByteWriter.Unhex(text.JReplaceAll("[:\\-\\s]", ""));
        if (digest == null || digest.Length != SHA256.HashSizeInBytes) {
            throw new ArgumentException("A certificate fingerprint is 32 bytes of hex (SHA-256)", nameof(CertificateFingerprint));
        }
        return digest;
    }

    internal void Validate() {
        if (CaCertificateFile == null && Pin == null && !AllowUntrustedCertificate) {
            throw new ArgumentException("TLS needs a way to check the PLC's certificate: set CaCertificateFile or "
                    + "CertificateFingerprint, or AllowUntrustedCertificate to accept any certificate");
        }
        if ((ClientCertificateFile == null) != (ClientKeyFile == null)) {
            throw new ArgumentException("A client certificate needs both ClientCertificateFile and ClientKeyFile");
        }
    }
}

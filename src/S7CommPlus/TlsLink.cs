#nullable enable

using System.Security.Cryptography;
using HashAlgorithm = Org.BouncyCastle.Tls.HashAlgorithm;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using BcCertificate = Org.BouncyCastle.Tls.Certificate;

namespace S7CommPlus;

/// <summary>
/// TLS inside COTP on BouncyCastle's TLS API. The client exports the <c>EXPERIMENTAL_OMS</c> secret
/// (RFC 8446 exporter, empty context, 32 bytes) when the handshake completes, as s7commplus <c>_tls.py</c>
/// does; .NET's <c>SslStream</c> has no exporter.
/// </summary>
internal sealed class TlsLink : SecureLink {
    private static readonly Logger LOG = Logger.GetLogger(typeof(TlsLink));
    internal const string OMS_LABEL = "EXPERIMENTAL_OMS";
    internal const int OMS_LENGTH = 32;

    private static readonly int[] CIPHER_SUITES = {
        CipherSuite.TLS_AES_128_GCM_SHA256, CipherSuite.TLS_AES_256_GCM_SHA384, CipherSuite.TLS_CHACHA20_POLY1305_SHA256,
        CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256, CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
        CipherSuite.TLS_RSA_WITH_AES_128_GCM_SHA256, CipherSuite.TLS_RSA_WITH_AES_256_GCM_SHA384,
        CipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA256, CipherSuite.TLS_RSA_WITH_AES_256_CBC_SHA256,
    };

    private readonly IsoTcpTransport transport;
    private readonly TlsClientProtocol protocol = new();
    private readonly Client client;

    private TlsLink(IsoTcpTransport transport, Client client) {
        this.transport = transport;
        this.client = client;
    }

    /// <summary>The TLS client: S7 versions, suites and groups; certificate check; exporter at completion.</summary>
    private sealed class Client : DefaultTlsClient {
        private readonly TlsOptions options;
        internal readonly string host;
        internal byte[]? omsSecret;
        internal byte[]? peerFingerprint;
        internal bool complete;
        internal S7CommPlusException? failure;

        internal Client(TlsOptions options, string host) : base(new BcTlsCrypto(new SecureRandom())) {
            this.host = host;
            this.options = options;
        }

        protected override ProtocolVersion[] GetSupportedVersions() {
            return ProtocolVersion.TLSv13.DownTo(ProtocolVersion.TLSv12);
        }

        protected override int[] GetSupportedCipherSuites() {
            return TlsUtilities.GetSupportedCipherSuites(Crypto, CIPHER_SUITES);
        }

        protected override IList<int> GetSupportedGroups(IList<int> namedGroupRoles) {
            // PLCs reset the connection on groups they do not support; an S7-1500 negotiates X25519.
            return new List<int> { NamedGroup.x25519, NamedGroup.secp256r1 };
        }

        public override TlsAuthentication GetAuthentication() {
            return new Authentication(this);
        }

        public override void NotifyHandshakeComplete() {
            base.NotifyHandshakeComplete();
            complete = true;
            if (TlsUtilities.IsTlsV13(m_context)) {
                omsSecret = m_context.ExportKeyingMaterial(OMS_LABEL, Array.Empty<byte>(), OMS_LENGTH);
            } else {
                LOG.Warning("OMS exporter derivation needs TLS 1.3 (session is " + m_context.ServerVersion + ")");
            }
        }

        internal TlsContext Context => m_context;

        internal TlsOptions Options => options;
    }

    private sealed class Authentication : TlsAuthentication {
        private readonly Client client;

        internal Authentication(Client client) {
            this.client = client;
        }

        public void NotifyServerCertificate(TlsServerCertificate serverCertificate) {
            TlsCertificate[] list = serverCertificate.Certificate.GetCertificateList();
            if (list.Length == 0) {
                client.failure = new S7CommPlusException("PLC TLS certificate rejected: PLC presented no certificate");
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }
            try {
                CheckTrusted(client.Options, client.host, list);
            } catch (Exception e) when (e is CryptographicException || e is S7CommPlusException || e is IOException) {
                client.failure = new S7CommPlusException("PLC TLS certificate rejected: " + e.Message, e);
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }
            client.peerFingerprint = SHA256.HashData(list[0].GetEncoded());
        }

        public TlsCredentials? GetClientCredentials(Org.BouncyCastle.Tls.CertificateRequest certificateRequest) {
            try {
                return ClientCredentials(client, certificateRequest);
            } catch (Exception e) when (e is IOException or S7CommPlusException) {
                client.failure = e as S7CommPlusException ?? new S7CommPlusException("Cannot read the client certificate: " + e.Message, e);
                throw new TlsFatalAlert(AlertDescription.internal_error, e);
            }
        }
    }

    /// <summary>
    /// Checks the PLC's chain against the CA file and its name against the host connected to, when a CA
    /// file is set (the pin is checked after the handshake).
    /// </summary>
    private static void CheckTrusted(TlsOptions options, string host, TlsCertificate[] list) {
        if (options.CaCertificateFile == null) {
            return;
        }
        var roots = new X509Certificate2Collection();
        roots.ImportFromPemFile(options.CaCertificateFile);
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(roots);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        var leaf = LoadCertificate(list[0].GetEncoded());
        for (int i = 1; i < list.Length; i++) {
            chain.ChainPolicy.ExtraStore.Add(LoadCertificate(list[i].GetEncoded()));
        }
        if (!chain.Build(leaf)) {
            string status = string.Join(", ", chain.ChainStatus.Select(s => s.StatusInformation.Trim()));
            throw new S7CommPlusException("the certificate does not chain to the CA file (" + status + ")");
        }
        // Only the subject alternative names count, as in Python's ssl.
        if (!leaf.MatchesHostname(host, allowWildcards: true, allowCommonName: false)) {
            throw new S7CommPlusException("the certificate is not for " + host);
        }
    }

    private static X509Certificate2 LoadCertificate(byte[] der) {
#if NET9_0_OR_GREATER
        return X509CertificateLoader.LoadCertificate(der);
#else
        return new X509Certificate2(der);
#endif
    }

    /// <summary>The client certificate and key, signing with a scheme the PLC asked for, or null.</summary>
    private static TlsCredentials? ClientCredentials(Client client, Org.BouncyCastle.Tls.CertificateRequest request) {
        TlsOptions options = client.Options;
        if (options.ClientCertificateFile == null || options.ClientKeyFile == null) {
            return null;
        }
        var certificates = new List<TlsCertificate>();
        var crypto = (BcTlsCrypto)client.Crypto;
        using (var reader = new StreamReader(options.ClientCertificateFile)) {
            var pem = new PemReader(reader);
            object item;
            while ((item = pem.ReadObject()) != null) {
                if (item is Org.BouncyCastle.X509.X509Certificate x509) {
                    certificates.Add(crypto.CreateCertificate(x509.GetEncoded()));
                }
            }
        }
        if (certificates.Count == 0) {
            throw new S7CommPlusException("No certificate in " + options.ClientCertificateFile);
        }
        AsymmetricKeyParameter key;
        using (var reader = new StreamReader(options.ClientKeyFile)) {
            object item = new PemReader(reader).ReadObject();
            key = item switch {
                AsymmetricCipherKeyPair pair => pair.Private,
                AsymmetricKeyParameter parameter when parameter.IsPrivate => parameter,
                _ => throw new S7CommPlusException("The client key must be an unencrypted PEM private key"),
            };
        }
        TlsContext context = client.Context;
        bool tls13 = TlsUtilities.IsTlsV13(context);
        var offered = request.SupportedSignatureAlgorithms;
        SignatureAndHashAlgorithm? chosen = null;
        foreach (SignatureAndHashAlgorithm candidate in Preferred(key, tls13)) {
            if (offered == null || offered.Contains(candidate)) {
                chosen = candidate;
                break;
            }
        }
        if (chosen == null) {
            throw new S7CommPlusException("The PLC accepts no signature scheme the client key can make");
        }
        var certificate = new BcCertificate(tls13 ? request.GetCertificateRequestContext() : null,
                certificates.Select(c => new CertificateEntry(c, null)).ToArray());
        return new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(context), crypto, key, certificate, chosen);
    }

    private static IEnumerable<SignatureAndHashAlgorithm> Preferred(AsymmetricKeyParameter key, bool tls13) {
        switch (key) {
            case Org.BouncyCastle.Crypto.Parameters.ECPrivateKeyParameters:
                yield return SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha256, SignatureAlgorithm.ecdsa);
                yield return SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha384, SignatureAlgorithm.ecdsa);
                break;
            case Org.BouncyCastle.Crypto.Parameters.RsaKeyParameters:
                yield return SignatureAndHashAlgorithm.rsa_pss_rsae_sha256;
                yield return SignatureAndHashAlgorithm.rsa_pss_rsae_sha384;
                if (!tls13) {
                    yield return SignatureAndHashAlgorithm.GetInstance(HashAlgorithm.sha256, SignatureAlgorithm.rsa);
                }
                break;
            case Org.BouncyCastle.Crypto.Parameters.Ed25519PrivateKeyParameters:
                yield return SignatureAndHashAlgorithm.ed25519;
                break;
        }
    }

    internal static async Task<TlsLink> StartAsync(IsoTcpTransport transport, string host, TlsOptions options,
            CancellationToken cancellationToken) {
        if (options.CaCertificateFile == null && options.Pin == null) {
            LOG.Warning("TLS without a CA or a certificate fingerprint: the PLC certificate is not verified");
        }
        var link = new TlsLink(transport, new Client(options, host));
        try {
            link.protocol.Connect(link.client);
            await link.FlushAsync(cancellationToken).ConfigureAwait(false);
            while (!link.client.complete) {
                link.protocol.OfferInput(await transport.ReceiveAsync(cancellationToken).ConfigureAwait(false));
                await link.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        } catch (IOException e) {
            throw link.client.failure ?? new S7CommPlusException("TLS handshake failed: " + e.Message, e);
        }
        CheckPin(options, link.client.peerFingerprint);
        LOG.Fine("TLS session established");
        return link;
    }

    /// <summary>Raises unless the peer certificate matches the pin, when one is set.</summary>
    internal static void CheckPin(TlsOptions options, byte[]? peerFingerprint) {
        if (options.Pin == null) {
            return;
        }
        if (peerFingerprint == null) {
            throw new S7CommPlusException("PLC did not present a TLS certificate to pin");
        }
        if (!CryptographicOperations.FixedTimeEquals(peerFingerprint, options.Pin)) {
            throw new S7CommPlusException("PLC TLS certificate does not match the pinned fingerprint (expected "
                    + ByteWriter.Hex(options.Pin) + ", got " + ByteWriter.Hex(peerFingerprint) + ")");
        }
    }

    /// <summary>The TLS records BouncyCastle has ready to send.</summary>
    private byte[] TakeOutput() {
        byte[] output = new byte[protocol.GetAvailableOutputBytes()];
        protocol.ReadOutput(output, 0, output.Length);
        return output;
    }

    private async Task FlushAsync(CancellationToken cancellationToken) {
        byte[] output = TakeOutput();
        if (output.Length > 0) {
            await transport.SendAsync(output, cancellationToken).ConfigureAwait(false);
        }
    }

    public byte[]? OmsSecret => client.omsSecret?.ToArray();

    public byte[]? PeerFingerprint => client.peerFingerprint?.ToArray();

    public bool Connected => !protocol.IsClosed && transport.Connected;

    public bool HasInput => protocol.GetAvailableInputBytes() > 0 || transport.HasInput;

    private void CheckOpen() {
        if (protocol.IsClosed) {
            throw new S7CommPlusConnectionLostException("TLS session closed by peer");
        }
    }

    /// <summary>A TLS alert or record error, which ends the session.</summary>
    private S7CommPlusConnectionLostException Lost(IOException e) {
        transport.Dispose();
        return new S7CommPlusConnectionLostException("TLS session failed: " + e.Message, e);
    }

    public async Task SendAsync(byte[] data, CancellationToken cancellationToken) {
        CheckOpen();
        try {
            protocol.WriteApplicationData(data, 0, data.Length);
        } catch (IOException e) {
            throw Lost(e);
        }
        await FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task WaitReadableAsync(CancellationToken cancellationToken) {
        return transport.WaitReadableAsync(cancellationToken);
    }

    public async Task<bool> FillAsync(CancellationToken cancellationToken) {
        if (protocol.GetAvailableInputBytes() > 0) {
            return true;
        }
        CheckOpen();
        byte[] records = await transport.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        try {
            protocol.OfferInput(records);
        } catch (IOException e) {
            throw Lost(e);
        }
        await FlushAsync(cancellationToken).ConfigureAwait(false);
        return protocol.GetAvailableInputBytes() > 0;
    }

    public async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken) {
        while (!await FillAsync(cancellationToken).ConfigureAwait(false)) {
            // a record without application data
        }
        byte[] data = new byte[protocol.GetAvailableInputBytes()];
        protocol.ReadInput(data, 0, data.Length);
        return data;
    }

    /// <summary>Closes the connection without a close_notify: <see cref="EndAsync"/> sends one.</summary>
    public void Dispose() {
        transport.Dispose();
    }

    /// <summary>Tells the PLC that no more data follows (a TLS close_notify).</summary>
    public async Task EndAsync(CancellationToken cancellationToken) {
        if (!protocol.IsClosed) {
            try {
                protocol.Close();
            } catch (IOException e) {
                throw Lost(e);
            }
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

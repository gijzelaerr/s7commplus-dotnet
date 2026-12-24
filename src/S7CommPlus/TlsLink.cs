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
        internal S7CommPlusException? certificateFailure;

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
                client.certificateFailure = new S7CommPlusException("PLC TLS certificate rejected: PLC presented no certificate");
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }
            try {
                CheckTrusted(client.Options, client.host, list);
            } catch (Exception e) when (e is CryptographicException || e is S7CommPlusException || e is IOException) {
                client.certificateFailure = new S7CommPlusException("PLC TLS certificate rejected: " + e.Message, e);
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
            }
            client.peerFingerprint = SHA256.HashData(list[0].GetEncoded());
        }

        public TlsCredentials? GetClientCredentials(Org.BouncyCastle.Tls.CertificateRequest certificateRequest) {
            return ClientCredentials(client, certificateRequest);
        }
    }

    /// <summary>
    /// Checks the PLC's chain against the CA file and its name against the host connected to, when a CA
    /// file is set (the pin is checked after the handshake).
    /// </summary>
    private static void CheckTrusted(TlsOptions options, string host, TlsCertificate[] list) {
        if (options.caCertificates == null) {
            return;
        }
        var roots = new X509Certificate2Collection();
        roots.ImportFromPemFile(options.caCertificates);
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
        if (options.clientCertificate == null || options.clientKey == null) {
            return null;
        }
        var certificates = new List<TlsCertificate>();
        var crypto = (BcTlsCrypto)client.Crypto;
        using (var reader = new StreamReader(options.clientCertificate)) {
            var pem = new PemReader(reader);
            object item;
            while ((item = pem.ReadObject()) != null) {
                if (item is Org.BouncyCastle.X509.X509Certificate x509) {
                    certificates.Add(crypto.CreateCertificate(x509.GetEncoded()));
                }
            }
        }
        if (certificates.Count == 0) {
            throw new S7CommPlusException("No certificate in " + options.clientCertificate);
        }
        AsymmetricKeyParameter key;
        using (var reader = new StreamReader(options.clientKey)) {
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

    internal static TlsLink Start(IsoTcpTransport transport, string host, TlsOptions options) {
        if (options.caCertificates == null && options.pinnedFingerprint == null) {
            LOG.Warning("TLS without a CA or a pinned fingerprint: the PLC certificate is not verified");
        }
        var link = new TlsLink(transport, new Client(options, host));
        try {
            link.protocol.Connect(link.client);
            link.Flush();
            while (!link.client.complete) {
                link.protocol.OfferInput(transport.Receive());
                link.Flush();
            }
        } catch (IOException e) {
            if (link.client.certificateFailure != null) {
                throw link.client.certificateFailure;
            }
            if (e is S7CommPlusException) {
                throw;
            }
            throw new S7CommPlusException("TLS handshake failed: " + e.Message, e);
        }
        CheckPin(options, link.client.peerFingerprint);
        LOG.Fine("TLS session established");
        return link;
    }

    /// <summary>Raises unless the peer certificate matches the pin, when one is set.</summary>
    internal static void CheckPin(TlsOptions options, byte[]? peerFingerprint) {
        if (options.pinnedFingerprint == null) {
            return;
        }
        if (peerFingerprint == null) {
            throw new S7CommPlusException("PLC did not present a TLS certificate to pin");
        }
        if (!CryptographicOperations.FixedTimeEquals(peerFingerprint, options.pinnedFingerprint)) {
            throw new S7CommPlusException("PLC TLS certificate does not match the pinned fingerprint (expected "
                    + ByteWriter.Hex(options.pinnedFingerprint) + ", got " + ByteWriter.Hex(peerFingerprint) + ")");
        }
    }

    private void Flush() {
        int available = protocol.GetAvailableOutputBytes();
        if (available > 0) {
            byte[] output = new byte[available];
            protocol.ReadOutput(output, 0, available);
            transport.Send(output);
        }
    }

    public byte[]? OmsSecret() {
        return client.omsSecret?.ToArray();
    }

    public byte[]? PeerFingerprint() {
        return client.peerFingerprint?.ToArray();
    }

    public void Send(byte[] data) {
        if (protocol.IsClosed) {
            throw new S7CommPlusException.ConnectionLostException("TLS session closed by peer");
        }
        try {
            protocol.WriteApplicationData(data, 0, data.Length);
            Flush();
        } catch (IOException e) when (e is not S7CommPlusException) {
            throw Lost(e);
        }
    }

    /// <summary>A TLS alert or record error, which ends the session.</summary>
    private S7CommPlusException Lost(IOException e) {
        transport.Dispose();
        return new S7CommPlusException.ConnectionLostException("TLS session failed: " + e.Message, e);
    }

    public bool WaitReadable(int millis) {
        return protocol.GetAvailableInputBytes() > 0 || transport.WaitReadable(millis);
    }

    public bool Fill() {
        if (protocol.GetAvailableInputBytes() > 0) {
            return true;
        }
        if (protocol.IsClosed) {
            throw new S7CommPlusException.ConnectionLostException("TLS session closed by peer");
        }
        byte[] records = transport.Receive();
        try {
            protocol.OfferInput(records);
            Flush();
        } catch (IOException e) when (e is not S7CommPlusException) {
            throw Lost(e);
        }
        return protocol.GetAvailableInputBytes() > 0;
    }

    public byte[] Receive() {
        while (true) {
            int available = protocol.GetAvailableInputBytes();
            if (available > 0) {
                byte[] data = new byte[available];
                protocol.ReadInput(data, 0, available);
                return data;
            }
            Fill();
        }
    }

    public void SetTimeout(int millis) {
        transport.SetTimeout(millis);
    }

    public bool Connected() {
        return !protocol.IsClosed && transport.Connected();
    }

    public void Dispose() {
        try {
            protocol.Close();
            Flush();
        } catch (Exception) {
            // best effort
        }
        transport.Dispose();
    }
}

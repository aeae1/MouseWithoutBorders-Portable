// Licensed under the MIT license.
#nullable enable
using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MouseWithoutBorders.Core;

// A short-lived setup channel. No application frames are exposed until both
// participants confirm the same exchange, or prove possession of a saved key.
internal sealed class PairChannel : IAsyncDisposable
{
    private const int HelloLimit = 4096;
    private const int MessageLimit = 65536;
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(10);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly SslStream tls;
    private readonly X509Certificate2? certificate;

    private PairChannel(Stream transport, bool isServer)
    {
        tls = new SslStream(transport, leaveInnerStreamOpen: false);
        if (isServer)
        {
            certificate = CreateCertificate();
        }
    }

    internal string RemoteHello { get; private set; } = string.Empty;

    // The callback must check the expected invitation and device identifiers
    // before showing the digits. Never put credentials in the public hello.
    internal static Task<PairChannel> OpenAsync(Stream transport, bool isServer, string publicHello,
        Func<string, string, CancellationToken, Task<bool>> confirm, CancellationToken token) =>
        AuthenticateAsync(transport, isServer, publicHello, confirm, null, token);

    internal static Task<PairChannel> OpenKnownAsync(Stream transport, bool isServer, string sharedKey, CancellationToken token) =>
        AuthenticateAsync(transport, isServer, null, null, sharedKey, token);

    private static async Task<PairChannel> AuthenticateAsync(Stream transport, bool isServer, string? hello,
        Func<string, string, CancellationToken, Task<bool>>? confirm, string? key, CancellationToken token)
    {
        PairChannel? channel = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(IoTimeout);
        try
        {
            token.ThrowIfCancellationRequested();
            bool pairing = confirm != null;
            if (pairing ? string.IsNullOrEmpty(hello) || Utf8.GetByteCount(hello) > HelloLimit
                        : string.IsNullOrWhiteSpace(key) || key.Length < 4 || key.Length > 256)
            {
                throw new ArgumentException("Invalid setup greeting or key.");
            }

            channel = new PairChannel(transport, isServer);
            byte[] binding = await channel.StartTlsAsync(pairing, deadline.Token).ConfigureAwait(false);
            if (pairing)
            {
                string digits = await channel.CompareAsync(binding, hello!, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                deadline.CancelAfter(TimeSpan.FromMinutes(2));
                await channel.ConfirmAsync(digits, confirm!, deadline.Token).ConfigureAwait(false);
            }
            else
            {
                await channel.ProveKeyAsync(binding, key!, deadline.Token).ConfigureAwait(false);
            }

            deadline.Token.ThrowIfCancellationRequested();
            return channel;
        }
        catch
        {
            if (channel != null)
            {
                await channel.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                transport.Dispose();
            }

            throw;
        }
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=MWB Setup", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var now = DateTimeOffset.UtcNow;
        var cert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddMinutes(10));
        if (!OperatingSystem.IsWindows())
        {
            return cert;
        }

        // Schannel needs a named key. A temporary user-key import (without
        // PersistKeySet) is removed on disposal. No CA or trust store changes.
        using (cert)
        {
            byte[] pfx = cert.Export(X509ContentType.Pfx);
            try
            {
                return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
        }
    }

    private async Task<byte[]> StartTlsAsync(bool pairing, CancellationToken token)
    {
        var protocol = new SslApplicationProtocol(pairing ? "mwb-pair/1" : "mwb-group/1");
        if (certificate != null)
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ApplicationProtocols = [protocol],
                ServerCertificate = certificate,
                AllowRenegotiation = false,
                AllowTlsResume = false,
            }, token).ConfigureAwait(false);
        }
        else
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [protocol],
                TargetHost = "mwb-setup.invalid",
                AllowRenegotiation = false,
                AllowTlsResume = false,
                CertificateChainPolicy = new X509ChainPolicy
                {
                    DisableCertificateDownloads = true,
                    RevocationMode = X509RevocationMode.NoCheck,
                },
                // This one-use self-signed certificate is authenticated below by
                // the comparison or the key proof, never by its name or issuer.
                RemoteCertificateValidationCallback = static (_, cert, _, _) =>
                    cert != null && cert.GetKeyAlgorithm() == "1.2.840.10045.2.1",
            }, token).ConfigureAwait(false);
        }

        if (tls.NegotiatedApplicationProtocol != protocol || !tls.IsEncrypted ||
            tls.SslProtocol is not (SslProtocols.Tls12 or SslProtocols.Tls13))
        {
            throw new AuthenticationException("Unsupported setup connection.");
        }

        // RFC 5929 tls-server-end-point for the single-use SHA-256 certificate.
        return (certificate ?? tls.RemoteCertificate!).GetCertHash(HashAlgorithmName.SHA256);
    }

    private async Task<byte[]> ExchangeAsync(byte[] local, CancellationToken token)
    {
        byte[] remote = new byte[local.Length];
        await tls.WriteAsync(local, token).ConfigureAwait(false);
        await tls.ReadExactlyAsync(remote, token).ConfigureAwait(false);
        return remote;
    }

    private async Task<string> CompareAsync(byte[] binding, string hello, CancellationToken token)
    {
        bool server = tls.IsServer;
        await WriteFrameAsync(tls, hello, HelloLimit, token).ConfigureAwait(false);
        RemoteHello = await ReadFrameAsync(tls, HelloLimit, token).ConfigureAwait(false);

        // Bind the comparison to a specific TLS endpoint and the exact two
        // public identities, ordered client first. Every field is 32 bytes.
        byte[] clientHello = SHA256.HashData(Utf8.GetBytes(server ? RemoteHello : hello));
        byte[] serverHello = SHA256.HashData(Utf8.GetBytes(server ? hello : RemoteHello));
        byte[] context = SHA256.HashData([.."MWB compare v1"u8, ..binding, ..clientHello, ..serverHello]);

        // Use a short-authentication-string commitment as in the Matrix
        // verification flow, with the TLS server endpoint as the channel binding.
        // Both sides commit before either nonce is revealed. The role separates
        // the two commitments. Digits are computed locally and never exchanged.
        byte[] nonce = RandomNumberGenerator.GetBytes(32);
        byte[] commitment = Commit(context, server, nonce);
        byte[] peerCommitment = await ExchangeAsync(commitment, token).ConfigureAwait(false);
        byte[] peerNonce = await ExchangeAsync(nonce, token).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(Commit(context, !server, peerNonce), peerCommitment))
        {
            throw new AuthenticationException("The pairing exchange changed. Try again.");
        }

        byte[] result = SHA256.HashData([..context, ..(server ? peerNonce : nonce), ..(server ? nonce : peerNonce)]);
        return (BinaryPrimitives.ReadUInt64BigEndian(result) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private static byte[] Commit(byte[] context, bool server, byte[] nonce) =>
        SHA256.HashData([..context, server ? (byte)1 : (byte)0, ..nonce]);

    private async Task ConfirmAsync(string digits, Func<string, string, CancellationToken, Task<bool>> confirm, CancellationToken token)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Once one user approves, the other can still cancel. Read through the
        // final acknowledgement so a disconnect also dismisses a pending prompt.
        Task decision = ReadSignalAsync(1, Task.CompletedTask, pending.Token);
        Task ready = ReadSignalAsync(2, decision, pending.Token);
        try
        {
            Task<bool> local = confirm(RemoteHello, digits, pending.Token).WaitAsync(pending.Token);
            if (await Task.WhenAny(ready, local).ConfigureAwait(false) == ready)
            {
                await ready.ConfigureAwait(false);
            }

            bool accepted = await local.ConfigureAwait(false);
            await tls.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, token).ConfigureAwait(false);
            if (!accepted)
            {
                throw new AuthenticationException("Pairing canceled.");
            }

            await decision.ConfigureAwait(false);
            await tls.WriteAsync(new byte[] { 2 }, token).ConfigureAwait(false);
            await ready.ConfigureAwait(false);
        }
        finally
        {
            pending.Cancel();
            if (!ready.IsCompletedSuccessfully)
            {
                try { await ready.ConfigureAwait(false); }
                catch (Exception e) when (e is OperationCanceledException or IOException or AuthenticationException or ObjectDisposedException) { }
            }
        }
    }

    private async Task ReadSignalAsync(byte expected, Task previous, CancellationToken token)
    {
        await previous.ConfigureAwait(false);
        byte[] signal = new byte[1];
        await tls.ReadExactlyAsync(signal, token).ConfigureAwait(false);
        if (signal[0] != expected)
        {
            throw new AuthenticationException("Pairing declined by the other PC.");
        }
    }

    private async Task ProveKeyAsync(byte[] binding, string sharedKey, CancellationToken token)
    {
        bool server = tls.IsServer;
        byte[] nonce = RandomNumberGenerator.GetBytes(32);
        byte[] other = await ExchangeAsync(nonce, token).ConfigureAwait(false);
        byte[] salt = SHA256.HashData([.."MWB group v1"u8, ..binding, ..(server ? other : nonce), ..(server ? nonce : other)]);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(sharedKey, salt, 600000, HashAlgorithmName.SHA256, 32);
        try
        {
            // The server only replies after checking the client's proof.
            byte[] client = HMACSHA256.HashData(key, "MWB client proof v1"u8);
            byte[] host = HMACSHA256.HashData(key, "MWB server proof v1"u8);
            byte[] proof = new byte[32];
            if (server)
            {
                await tls.ReadExactlyAsync(proof, token).ConfigureAwait(false);
                if (!CryptographicOperations.FixedTimeEquals(proof, client))
                {
                    // Explicit refusal distinguishes a stale saved key from a dropped connection.
                    await tls.WriteAsync(new byte[] { 0 }, token).ConfigureAwait(false);
                    throw new AuthenticationException("The shared keys do not match.");
                }

                await tls.WriteAsync((byte[])[1, ..host], token).ConfigureAwait(false);
            }
            else
            {
                await tls.WriteAsync(client, token).ConfigureAwait(false);
                byte[] status = new byte[1];
                await tls.ReadExactlyAsync(status, token).ConfigureAwait(false);
                if (status[0] != 1)
                {
                    throw new AuthenticationException("The shared keys do not match.");
                }

                await tls.ReadExactlyAsync(proof, token).ConfigureAwait(false);
                if (!CryptographicOperations.FixedTimeEquals(proof, host))
                {
                    throw new AuthenticationException("Could not verify the other PC.");
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    internal async Task SendAsync(string json, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(IoTimeout);
        await WriteFrameAsync(tls, json, MessageLimit, timeout.Token).ConfigureAwait(false);
    }

    internal async Task<string> ReceiveAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(IoTimeout);
        return await ReadFrameAsync(tls, MessageLimit, timeout.Token).ConfigureAwait(false);
    }

    private static async Task WriteFrameAsync(Stream stream, string value, int max, CancellationToken token)
    {
        int count = Utf8.GetByteCount(value);
        if (count == 0 || count > max)
        {
            throw new InvalidDataException("Invalid setup message size.");
        }

        byte[] frame = new byte[4 + count];
        BinaryPrimitives.WriteInt32BigEndian(frame, count);
        Utf8.GetBytes(value, frame.AsSpan(4));
        try
        {
            await stream.WriteAsync(frame, token).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(frame);
        }
    }

    internal static async Task<string> ReadFrameAsync(Stream stream, int max, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int count = BinaryPrimitives.ReadInt32BigEndian(header);
        if (count <= 0 || count > max)
        {
            throw new InvalidDataException("Invalid setup message size.");
        }

        byte[] body = new byte[count];
        try
        {
            await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
            return Utf8.GetString(body);
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("Invalid setup message encoding.", error);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(body);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await tls.DisposeAsync().ConfigureAwait(false); }
        finally { certificate?.Dispose(); }
    }
}

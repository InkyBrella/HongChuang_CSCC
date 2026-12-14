using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HongChuangLink.Host;

namespace HongChuangLink.Probe;

public sealed record VirtualPhoneState(string Host, int Port, string DeviceId, string CaDerBase64, string ServerPin, string ClientPkcs8Base64);

public sealed partial class VirtualPhoneClient : IDisposable
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private readonly string _host; private readonly int _port; private readonly string _caDerBase64;
    private readonly string _serverPin; private readonly ECDsa _clientKey; private readonly HttpClient _http;
    private string _deviceId; private string? _sessionToken;

    public string Host => _host; public int Port => _port;
    public string DeviceId => _deviceId; public string CaDerBase64 => _caDerBase64;
    public string ServerPin => _serverPin; public string? SessionToken => _sessionToken;

    private VirtualPhoneClient(string host, int port, string deviceId, string caDerBase64, string serverPin, ECDsa clientKey)
    {
        _host = host; _port = port; _deviceId = deviceId;
        _caDerBase64 = caDerBase64; _serverPin = serverPin;
        _clientKey = clientKey;
        HttpClientHandler handler = new();
        handler.SslProtocols = SslProtocols.Tls13;
        handler.AllowAutoRedirect = false;
        handler.ServerCertificateCustomValidationCallback = (_, cert, chain, _) => ValidateServerCertificate(cert, chain);
        _http = new HttpClient(handler);
    }

    public static VirtualPhoneClient CreateNew(string host, int port, string caDerBase64, string serverPin) => new(host, port, string.Empty, caDerBase64, serverPin, ECDsa.Create(ECCurve.NamedCurves.nistP256));

    public static VirtualPhoneClient FromState(VirtualPhoneState state)
    {
        ECDsa key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(state.ClientPkcs8Base64), out _);
        return new VirtualPhoneClient(state.Host, state.Port, state.DeviceId, state.CaDerBase64, state.ServerPin, key);
    }

    public static async Task<VirtualPhoneClient> LoadStateFileAsync(string path, CancellationToken ct = default)
    {
        await using FileStream stream = File.OpenRead(path);
        VirtualPhoneState state = await JsonSerializer.DeserializeAsync<VirtualPhoneState>(stream, WebJson, ct) ?? throw new InvalidDataException("State file is empty or invalid.");
        return FromState(state);
    }

    public VirtualPhoneState ExportState() => new(_host, _port, _deviceId, _caDerBase64, _serverPin, Convert.ToBase64String(_clientKey.ExportPkcs8PrivateKey()));

    public Task SaveStateFileAsync(string path, CancellationToken ct = default) => File.WriteAllTextAsync(path, JsonSerializer.Serialize(ExportState(), WebJson), ct);

    private bool ValidateServerCertificate(X509Certificate2? cert, X509Chain? chain)
    {
        if (cert is null) return false;
        try
        {
            using X509Certificate2 caCert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(_caDerBase64));
            using X509Chain verifier = new();
            verifier.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            verifier.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            verifier.ChainPolicy.CustomTrustStore.Add(caCert);
            if (!verifier.Build(cert)) return false;
            byte[] pinBytes = DecodeBase64Flexible(_serverPin);
            byte[] leafHash = SHA256.HashData(cert.PublicKey.ExportSubjectPublicKeyInfo());
            return CryptographicOperations.FixedTimeEquals(leafHash, pinBytes);
        }
        catch (Exception) { return false; }
    }

    private static byte[] DecodeBase64Flexible(string value)
    {
        string normalized = value.Trim().Replace('-', '+').Replace('_', '/');
        int remainder = normalized.Length % 4;
        if (remainder == 2) { normalized += "=="; } else if (remainder == 3) { normalized += "="; }
        return Convert.FromBase64String(normalized);
    }

    private string BaseUrl => $"https://{_host}:{_port}";

    private HttpRequestMessage BuildRequest(HttpMethod method, string path, object? body, byte[]? rawBody, string? bearer, (string Name, string Value)? header)
    {
        HttpRequestMessage request = new(method, BaseUrl + path);
        if (bearer is not null) request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {bearer}");
        if (header is not null) request.Headers.TryAddWithoutValidation(header.Value.Name, header.Value.Value);
        request.Content = rawBody is not null ? new ByteArrayContent(rawBody) : body is not null ? JsonContent.Create(body, options: WebJson) : null;
        return request;
    }

    private async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<T>(WebJson, ct) ?? throw new InvalidOperationException("Response body is empty or invalid.");

    private async Task<T> SendForJsonAsync<T>(HttpMethod method, string path, object? body, string? bearer, (string Name, string Value)? header, CancellationToken ct)
    {
        using HttpRequestMessage request = BuildRequest(method, path, body, null, bearer, header);
        using HttpResponseMessage response = await _http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await ReadJsonAsync<T>(response, ct);
    }

    public async Task<string> PairWithQrTokenAsync(string token, string clientName = "VirtualPhone-DotNet", CancellationToken ct = default)
    {
        object payload = new { token, clientName, clientInstanceId = Guid.NewGuid().ToString("N"), clientPublicKey = Convert.ToBase64String(_clientKey.ExportSubjectPublicKeyInfo()), clientKeyTier = "software" };
        using HttpRequestMessage request = BuildRequest(HttpMethod.Post, "/v1/pair", payload, null, null, null);
        using HttpResponseMessage response = await _http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Created)
        {
            _deviceId = (await ReadJsonAsync<PairAccepted>(response, ct)).DeviceId;
            return _deviceId;
        }
        if (response.StatusCode != HttpStatusCode.Accepted) throw new InvalidOperationException($"Pairing failed with status {(int)response.StatusCode}.");
        PairPending pending = await ReadJsonAsync<PairPending>(response, ct);
        while (true)
        {
            await Task.Delay(150, ct);
            RedemptionStatus status = await SendForJsonAsync<RedemptionStatus>(HttpMethod.Get, $"/v1/pair/redemptions/{pending.RedemptionId}", null, null, ("X-Pair-Token", pending.PollToken), ct);
            if (status.Status == "approved")
            {
                _deviceId = status.DeviceId ?? throw new InvalidOperationException("Approved redemption is missing deviceId.");
                return _deviceId;
            }
            if (status.Status is "rejected" or "expired") throw new InvalidOperationException($"Pairing was {status.Status}.");
        }
    }

    public async Task<string> AuthenticateSessionAsync(CancellationToken ct = default)
    {
        byte[] clientNonce = RandomNumberGenerator.GetBytes(32);
        string clientNonceHex = Convert.ToHexString(clientNonce).ToLowerInvariant();
        ChallengeReply challenge = await SendForJsonAsync<ChallengeReply>(HttpMethod.Post, "/v1/auth/challenge", new ChallengeRequest(_deviceId, clientNonceHex), null, null, ct);
        byte[] serverNonce = Convert.FromHexString(challenge.ServerNonce);
        byte[] serverPublicKey = Convert.FromBase64String(challenge.ServerPublicKey);
        byte[] serverSignature = Convert.FromBase64String(challenge.ServerSignature);
        byte[] serverTranscript = DeviceSessionAuth.BuildServerChallengeTranscript(_deviceId, clientNonce, serverNonce);
        bool valid;
        if (challenge.Algorithm.Contains("RSA", StringComparison.OrdinalIgnoreCase))
        {
            using RSA rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(serverPublicKey, out _);
            valid = rsa.VerifyData(serverTranscript, serverSignature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        else
        {
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(serverPublicKey, out _);
            valid = ecdsa.VerifyData(serverTranscript, serverSignature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        if (!valid) throw new CryptographicException("Server signature verification failed.");
        byte[] clientTranscript = DeviceSessionAuth.BuildClientChallengeTranscript(_deviceId, clientNonce, serverNonce, DecodeBase64Flexible(_serverPin));
        string signature = Convert.ToBase64String(_clientKey.SignData(clientTranscript, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        SessionReply session = await SendForJsonAsync<SessionReply>(HttpMethod.Post, "/v1/auth/session", new SessionRequest(challenge.ChallengeId, _deviceId, signature), null, null, ct);
        _sessionToken = session.SessionToken;
        return _sessionToken;
    }

    public async Task<string> IssueWsTicketAsync(CancellationToken ct = default)
    {
        string token = _sessionToken ?? await AuthenticateSessionAsync(ct);
        string clientNonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        WsTicketReply reply = await SendForJsonAsync<WsTicketReply>(HttpMethod.Post, "/v1/auth/ws-ticket", new WsTicketRequest(clientNonce), token, null, ct);
        return reply.WsTicket;
    }

    public async Task<(int StatusCode, string MessageId, bool Duplicate)> SendMessageAsync(string content, string? title = null, string? requestId = null, CancellationToken ct = default)
    {
        string token = _sessionToken ?? await AuthenticateSessionAsync(ct);
        requestId ??= Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        string kind = content.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || content.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "link" : "text";
        using HttpRequestMessage request = BuildRequest(HttpMethod.Post, "/v1/messages", new MessageRequest(content, title, requestId, kind), null, token, null);
        using HttpResponseMessage response = await _http.SendAsync(request, ct);
        MessageReply reply = await ReadJsonAsync<MessageReply>(response, ct);
        return ((int)response.StatusCode, reply.MessageId, reply.Duplicate);
    }

    public async Task<string> UploadFileAsync(string filePath, CancellationToken ct = default)
    {
        string token = _sessionToken ?? await AuthenticateSessionAsync(ct);
        byte[] fileBytes = await File.ReadAllBytesAsync(filePath, ct);
        string sha256 = Convert.ToHexString(SHA256.HashData(fileBytes)).ToLowerInvariant();
        string requestId = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        UploadBeginReply begin = await SendForJsonAsync<UploadBeginReply>(HttpMethod.Post, "/v1/uploads", new UploadBeginRequest(requestId, Path.GetFileName(filePath), fileBytes.LongLength, sha256), token, null, ct);
        int chunkSize = begin.ChunkSize > 0 ? begin.ChunkSize : 1048576;
        for (int offset = 0; offset < fileBytes.Length; offset += chunkSize)
        {
            int length = Math.Min(chunkSize, fileBytes.Length - offset);
            byte[] chunk = fileBytes[offset..(offset + length)];
            string chunkSha256 = Convert.ToHexString(SHA256.HashData(chunk)).ToLowerInvariant();
            using HttpRequestMessage chunkRequest = BuildRequest(HttpMethod.Put, $"/v1/uploads/{begin.UploadId}/chunks/{offset}", null, chunk, token, ("X-Chunk-Sha256", chunkSha256));
            using HttpResponseMessage chunkResponse = await _http.SendAsync(chunkRequest, ct);
            chunkResponse.EnsureSuccessStatusCode();
        }
        using HttpRequestMessage completeRequest = BuildRequest(HttpMethod.Post, $"/v1/uploads/{begin.UploadId}/complete", new { }, null, token, null);
        using HttpResponseMessage completeResponse = await _http.SendAsync(completeRequest, ct);
        completeResponse.EnsureSuccessStatusCode();
        return begin.UploadId;
    }

    public async Task<string> DownloadActiveOfferAsync(string destinationPath, CancellationToken ct = default)
    {
        string token = _sessionToken ?? await AuthenticateSessionAsync(ct);
        OfferList offers = await SendForJsonAsync<OfferList>(HttpMethod.Get, "/v1/offers", null, token, null, ct);
        if (offers.Offers.Count == 0) throw new InvalidOperationException("No active offers available.");
        string offerId = offers.Offers[0].OfferId;
        OfferDetail detail = await SendForJsonAsync<OfferDetail>(HttpMethod.Get, $"/v1/offers/{offerId}", null, token, null, ct);
        int chunkSize = detail.ChunkSize > 0 ? detail.ChunkSize : 1048576;
        using IncrementalHash fileHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using FileStream output = File.Create(destinationPath);
        for (int i = 0; i < detail.ChunkSha256.Count; i++)
        {
            using HttpRequestMessage chunkRequest = BuildRequest(HttpMethod.Get, $"/v1/offers/{offerId}/chunks/{i * chunkSize}", null, null, token, null);
            using HttpResponseMessage chunkResponse = await _http.SendAsync(chunkRequest, ct);
            chunkResponse.EnsureSuccessStatusCode();
            byte[] chunk = await chunkResponse.Content.ReadAsByteArrayAsync(ct);
            string chunkSha256 = Convert.ToHexString(SHA256.HashData(chunk)).ToLowerInvariant();
            if (chunkSha256 != detail.ChunkSha256[i]) throw new CryptographicException($"Chunk {i} hash mismatch.");
            await output.WriteAsync(chunk, ct);
            fileHash.AppendData(chunk);
        }
        if (Convert.ToHexString(fileHash.GetHashAndReset()).ToLowerInvariant() != detail.Sha256) throw new CryptographicException("Downloaded file hash mismatch.");
        return offerId;
    }

    public void Dispose()
    {
        _http.Dispose();
        _clientKey.Dispose();
    }

    private sealed record PairAccepted(string DeviceId);
    private sealed record PairPending(string RedemptionId, string PollToken);
    private sealed record RedemptionStatus(string Status, string? DeviceId);
    private sealed record ChallengeRequest(string DeviceId, string ClientNonce);
    private sealed record ChallengeReply(string ChallengeId, string ServerNonce, string Algorithm, string ServerPublicKey, string ServerSignature);
    private sealed record SessionRequest(string ChallengeId, string DeviceId, string Signature);
    private sealed record SessionReply(string SessionToken);
    private sealed record WsTicketRequest(string ClientNonce);
    private sealed record WsTicketReply(string WsTicket);
    private sealed record MessageRequest(string Content, string? Title, string RequestId, string Kind);
    private sealed record MessageReply(string MessageId, bool Duplicate);
    private sealed record UploadBeginRequest(string RequestId, string FileName, long Size, string Sha256);
    private sealed record UploadBeginReply(string UploadId, int ChunkSize);
    private sealed record OfferItem(string OfferId);
    private sealed record OfferList(List<OfferItem> Offers);
    private sealed record OfferDetail(long Size, string Sha256, int ChunkSize, List<string> ChunkSha256);
}

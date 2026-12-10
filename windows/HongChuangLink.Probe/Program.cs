using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using HongChuangLink.Core;
using HongChuangLink.Host;
using HongChuangLink.Media;
using Microsoft.Extensions.Hosting;

if (args is ["--help"])
{
    PrintUsage();
    return 0;
}

if (args.Length > 0 && args[0] == "--inspect-h264")
{
    return await RunInspectAsync(args);
}

if (args.Length > 0 && args[0] == "--trust-matrix-host")
{
    return await RunTrustMatrixHostAsync(args);
}

if (args.Length > 0 && args[0] == "--crash-enumerate")
{
    return await RunCrashEnumerateAsync(args);
}

if (args.Length > 0 && args[0] == "--key-tier")
{
    return await RunKeyTierAsync(args);
}

if (args.Length is not (4 or 6) ||
    args[0] != "--host" ||
    args[2] != "--port" ||
    (args.Length == 6 && args[4] != "--certificate-ip") ||
    !IPAddress.TryParse(args[1], out var address) ||
    !IsUnicastIpv4(address) ||
    !int.TryParse(args[3], out var port) || port is < 1 or > 65535)
{
    PrintUsage();
    return 2;
}

var certificateAddress = address;
if (args.Length == 6)
{
    if (!IPAddress.TryParse(args[5], out var parsedCertificate) || !IsUnicastIpv4(parsedCertificate))
    {
        PrintUsage();
        return 2;
    }

    certificateAddress = parsedCertificate;
}

try
{
    using var identity = ProbeIdentity.Create(certificateAddress);
    await using var app = ProbeHost.Build(address, port, identity.ServerCertificate,
        () => Console.WriteLine("Received HongChuang-Link M0 WSS probe"));
    await app.StartAsync();
    Console.WriteLine($"M0 probe listening on https://{address}:{port}");
    if (!certificateAddress.Equals(address))
    {
        Console.WriteLine($"Certificate IP (SAN): {certificateAddress}");
    }
    Console.WriteLine($"CA DER (Base64): {identity.CaDerBase64}");
    Console.WriteLine($"Server public-key PIN: {identity.ServerPublicKeyPin}");
    await app.WaitForShutdownAsync();
    return 0;
}
catch (IOException error)
{
    Console.Error.WriteLine($"Cannot listen at {address}:{port}. {error.Message}");
    return 1;
}

static async Task<int> RunInspectAsync(string[] args)
{
    string? file = null;
    string? bmp = null;
    string? jsonOut = null;
    var maxFrames = 60;
    for (var index = 1; index < args.Length; index++)
    {
        switch (args[index])
        {
            case "--max-frames" when index + 1 < args.Length && int.TryParse(args[index + 1], out var framesArg):
                maxFrames = framesArg;
                index++;
                break;
            case "--bmp" when index + 1 < args.Length:
                bmp = args[index + 1];
                index++;
                break;
            case "--json" when index + 1 < args.Length:
                jsonOut = args[index + 1];
                index++;
                break;
            case var value when !value.StartsWith("--", StringComparison.Ordinal) && file is null:
                file = value;
                break;
            default:
                Console.Error.WriteLine($"Unrecognized option: {args[index]}");
                PrintUsage();
                return 2;
        }
    }

    if (file is null)
    {
        PrintUsage();
        return 2;
    }

    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("Media Foundation requires Windows.");
        return 2;
    }

    var annexB = await File.ReadAllBytesAsync(file);
    var inspection = MediaFoundationH264.InspectAnnexBStream(annexB, maxFrames, bmp);
    var json = JsonSerializer.Serialize(inspection, CreateJsonOptions());
    Console.WriteLine(json);
    if (!string.IsNullOrEmpty(jsonOut))
    {
        await File.WriteAllTextAsync(jsonOut, json);
    }

    return inspection.DecodedFrameCount > 0 ? 0 : 1;
}

static async Task<int> RunTrustMatrixHostAsync(string[] args)
{
    string? host = null;
    string? matrixOut = null;
    var port = 0;
    for (var index = 1; index < args.Length; index++)
    {
        switch (args[index])
        {
            case "--host" when index + 1 < args.Length:
                host = args[index + 1];
                index++;
                break;
            case "--port" when index + 1 < args.Length && int.TryParse(args[index + 1], out var portArg):
                port = portArg;
                index++;
                break;
            case "--matrix-input-out" when index + 1 < args.Length:
                matrixOut = args[index + 1];
                index++;
                break;
            default:
                Console.Error.WriteLine($"Unrecognized option: {args[index]}");
                PrintUsage();
                return 2;
        }
    }

    if (host is null || !IPAddress.TryParse(host, out var address) || !IsUnicastIpv4(address) ||
        port is < 0 or > 65535)
    {
        PrintUsage();
        return 2;
    }

    try
    {
        using var identityA = ProbeIdentity.Create(address);
        using var identityB = ProbeIdentity.Create(address);
        var tracker = new ProbeConnectionTracker();
        await using var app = ProbeHost.BuildTrustMatrixProbe(address, port, identityA.ServerCertificate,
            identityA.ServerPublicKeyPin, tracker,
            () => Console.WriteLine("Received HongChuang-Link M0 WSS probe"));
        await app.StartAsync();
        var actualPort = new Uri(app.Urls.Single()).Port;
        var payload = new
        {
            baseUrl = $"https://{address}:{actualPort}",
            address = address.ToString(),
            port = actualPort,
            caDerA = identityA.CaDerBase64,
            pinA = identityA.ServerPublicKeyPin,
            caDerB = identityB.CaDerBase64,
            pinB = identityB.ServerPublicKeyPin
        };
        var json = JsonSerializer.Serialize(payload, CreateJsonOptions());
        if (!string.IsNullOrEmpty(matrixOut))
        {
            await File.WriteAllTextAsync(matrixOut, json);
        }

        Console.WriteLine($"MATRIX_INPUT_JSON: {json}");
        await app.WaitForShutdownAsync();
        return 0;
    }
    catch (IOException error)
    {
        Console.Error.WriteLine($"Cannot listen at {address}:{port}. {error.Message}");
        return 1;
    }
}

static async Task<int> RunCrashEnumerateAsync(string[] args)
{
    string? jsonOut = null;
    for (var index = 1; index < args.Length; index++)
    {
        switch (args[index])
        {
            case "--json" when index + 1 < args.Length:
                jsonOut = args[index + 1];
                index++;
                break;
            default:
                Console.Error.WriteLine($"Unrecognized option: {args[index]}");
                PrintUsage();
                return 2;
        }
    }

    var payload = new byte[2 * UploadStore.ChunkUnit + 12345];
    for (var i = 0; i < payload.Length; i++)
    {
        payload[i] = (byte)((i * 31 + 17) | 1);
    }

    var mutations = new[]
    {
        UploadStorageMutation.None,
        UploadStorageMutation.OmitDataFlushBeforeMeta,
        UploadStorageMutation.PersistMetaBeforeDataWrite,
        UploadStorageMutation.InPlaceNonAtomicMetaWrite
    };
    var intervals = new[] { 1, 2 };
    var results = new List<object>();
    var allValid = true;
    foreach (var mutation in mutations)
    {
        foreach (var interval in intervals)
        {
            var stopwatch = Stopwatch.StartNew();
            var report = await CrashStateEnumerator.VerifyWorkloadAsync(payload, mutation, interval);
            stopwatch.Stop();
            var rowsOk = mutation == UploadStorageMutation.None
                ? report.ViolationCount == 0
                : report.ViolationCount > 0;
            allValid &= rowsOk;
            results.Add(new
            {
                mutation = mutation.ToString(),
                commitIntervalChunks = interval,
                statesChecked = report.TotalStatesChecked,
                violations = report.ViolationCount,
                elapsedMs = stopwatch.ElapsedMilliseconds,
                sampleViolations = report.Violations.Take(3).ToArray()
            });
        }
    }

    var json = JsonSerializer.Serialize(new { payloadBytes = payload.Length, results }, CreateJsonOptions());
    Console.WriteLine(json);
    if (!string.IsNullOrEmpty(jsonOut))
    {
        await File.WriteAllTextAsync(jsonOut, json);
    }

    return allValid ? 0 : 1;
}

static Task<int> RunKeyTierAsync(string[] args)
{
    string? stateArg = null;
    var keep = false;
    for (var index = 1; index < args.Length; index++)
    {
        switch (args[index])
        {
            case "--state" when index + 1 < args.Length:
                stateArg = args[index + 1];
                index++;
                break;
            case "--keep":
                keep = true;
                break;
            default:
                Console.Error.WriteLine($"Unrecognized option: {args[index]}");
                PrintUsage();
                return Task.FromResult(2);
        }
    }

    var isTemporary = string.IsNullOrEmpty(stateArg);
    var stateDirectory = isTemporary
        ? Directory.CreateTempSubdirectory("hcl-key-tier-").FullName
        : Path.GetFullPath(stateArg!);
    try
    {
        using (var identity = ProbeIdentity.CreateOrLoadPersistent(IPAddress.Loopback, stateDirectory,
                   preferHardwareRoot: true))
        {
            var caSha256 = Convert.ToHexString(SHA256.HashData(identity.Authority.RawData)).ToLowerInvariant();
            var json = JsonSerializer.Serialize(new
            {
                stateDirectory,
                keyStorageTier = identity.KeyStorageTier,
                serverId = identity.ServerId,
                caSha256
            }, CreateJsonOptions());
            Console.WriteLine(json);
        }

        if (keep)
        {
            return Task.FromResult(0);
        }

        ProbeIdentity.TryDeletePersistentHardwareKey(stateDirectory);
        if (isTemporary)
        {
            try
            {
                Directory.Delete(stateDirectory, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }

        return Task.FromResult(0);
    }
    catch (IOException error)
    {
        Console.Error.WriteLine($"Key tier probe failed: {error.Message}");
        return Task.FromResult(1);
    }
}

static bool IsUnicastIpv4(IPAddress candidate) =>
    candidate.AddressFamily == AddressFamily.InterNetwork &&
    candidate.GetAddressBytes()[0] is > 0 and < 224;

static void PrintUsage() => Console.WriteLine(
    "Usage:\n" +
    "  HongChuangLink.Probe --host <unicast IPv4> --port <1-65535> [--certificate-ip <unicast IPv4>]\n" +
    "  HongChuangLink.Probe --inspect-h264 <file.h264> [--max-frames <n>] [--bmp <out.bmp>] [--json <out.json>]\n" +
    "  HongChuangLink.Probe --trust-matrix-host --host <unicast IPv4> --port <0-65535> [--matrix-input-out <path.json>]\n" +
    "  HongChuangLink.Probe --crash-enumerate [--json <out.json>]\n" +
    "  HongChuangLink.Probe --key-tier [--state <dir>] [--keep]");

static JsonSerializerOptions CreateJsonOptions() => new(JsonSerializerDefaults.Web);

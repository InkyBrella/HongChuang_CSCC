using System.Security.Cryptography;
using System.Text.Json;

namespace HongChuangLink.Host;

public sealed record CrashEnumerationReport(int TotalStatesChecked, int ViolationCount, IReadOnlyList<string> Violations);

public sealed class SimulatedCrashFileSystem : IStorageFileSystem
{
    private const int CrashHeadBytes = 4096;

    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PendingWrite> _pending = new();
    private readonly List<SimulatedCrashFileSystem> _snapshots = new();
    private long _nextStreamId;

    public int FlushCount { get; private set; }

    public List<SimulatedCrashFileSystem> DrainSnapshots()
    {
        var snapshots = new List<SimulatedCrashFileSystem>(_snapshots);
        _snapshots.Clear();
        return snapshots;
    }

    public SimulatedCrashFileSystem Clone()
    {
        var clone = new SimulatedCrashFileSystem();
        foreach (var (path, content) in _files)
        {
            clone._files[path] = (byte[])content.Clone();
        }

        foreach (var directory in _directories)
        {
            clone._directories.Add(directory);
        }

        return clone;
    }

    public IEnumerable<byte[]> EnumerateFileContents(string directory)
    {
        var normalized = TrimDirectory(directory);
        return _files
            .Where(entry => string.Equals(Path.GetDirectoryName(entry.Key), normalized, StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Value)
            .ToList();
    }

    public void CreateDirectory(string path)
    {
        var current = path;
        while (!string.IsNullOrEmpty(current) && _directories.Add(current))
        {
            current = Path.GetDirectoryName(current);
        }
    }

    public IEnumerable<string> EnumerateDirectories(string path)
    {
        var normalized = TrimDirectory(path);
        return _directories
            .Where(directory => string.Equals(Path.GetDirectoryName(directory), normalized, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public void DeleteDirectory(string path, bool recursive)
    {
        var normalized = TrimDirectory(path);
        var prefix = normalized + Path.DirectorySeparatorChar;
        _directories.Remove(normalized);
        foreach (var file in _files.Keys
                     .Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                     .ToList())
        {
            _files.Remove(file);
        }

        foreach (var directory in _directories
                     .Where(entry => entry.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                     .ToList())
        {
            _directories.Remove(directory);
        }
    }

    public bool FileExists(string path) => _files.ContainsKey(path);

    public long GetFileLength(string path) =>
        _files.TryGetValue(path, out var content) ? content.Length : throw new FileNotFoundException("File not found.", path);

    public byte[] ReadAllBytes(string path) => (byte[])_files[path].Clone();

    public void DeleteFile(string path)
    {
        _files.Remove(path);
        _pending.RemoveAll(pending => string.Equals(pending.Path, path, StringComparison.OrdinalIgnoreCase));
    }

    public void WriteThroughFile(string path, ReadOnlySpan<byte> bytes)
    {
        CaptureSnapshots(landsData: false);
        EnsureParentDirectory(path);
        _files[path] = bytes.ToArray();
        CaptureSnapshots(landsData: true);
    }

    public void WriteInPlaceNonAtomic(string path, ReadOnlySpan<byte> bytes)
    {
        CaptureSnapshots(landsData: false);
        EnsureParentDirectory(path);
        _files[path] = bytes.ToArray();
        CaptureSnapshots(landsData: true);

        if (bytes.Length > 1)
        {
            var torn = Clone();
            torn._files[path] = bytes[..(bytes.Length / 2)].ToArray();
            _snapshots.Add(torn);
        }
    }

    public void MoveFileWriteThrough(string sourcePath, string destinationPath, bool overwrite)
    {
        if (!_files.TryGetValue(sourcePath, out var content))
        {
            throw new FileNotFoundException("Source file not found.", sourcePath);
        }

        if (!overwrite && _files.ContainsKey(destinationPath))
        {
            throw new IOException("Destination file already exists.");
        }

        CaptureSnapshots(landsData: false);
        EnsureParentDirectory(destinationPath);
        _files[destinationPath] = content;
        _files.Remove(sourcePath);
        _pending.RemoveAll(pending => string.Equals(pending.Path, sourcePath, StringComparison.OrdinalIgnoreCase));
        CaptureSnapshots(landsData: true);
    }

    public long GetAvailableFreeSpace(string rootPath) => long.MaxValue;

    public IStorageWriteStream OpenOrCreateDataStream(string path, long preallocationSize = 0)
    {
        EnsureParentDirectory(path);
        if (!_files.ContainsKey(path))
        {
            _files[path] = Array.Empty<byte>();
        }

        return new SimulatedWriteStream(this, path, ++_nextStreamId);
    }

    public Stream OpenReadStream(string path) => new MemoryStream(ReadAllBytes(path), writable: false);

    public void TryWriteMarkOfTheWeb(string destinationPath)
    {
    }

    private void CaptureSnapshots(bool landsData)
    {
        _snapshots.Add(Clone());
        if (landsData)
        {
            CaptureHeadSnapshot();
        }
    }

    private void CaptureHeadSnapshot()
    {
        if (_pending.Count == 0)
        {
            return;
        }

        var head = Clone();
        foreach (var pending in _pending)
        {
            var available = CrashHeadBytes - pending.Offset;
            if (available <= 0)
            {
                continue;
            }

            var take = (int)Math.Min(pending.Data.Length, available);
            head.ApplyToFiles(pending.Path, pending.Offset, pending.Data.AsSpan(0, take));
        }

        _snapshots.Add(head);
    }

    private void EnsureParentDirectory(string path)
    {
        if (Path.GetDirectoryName(path) is { } parent)
        {
            CreateDirectory(parent);
        }
    }

    private void ApplyToFiles(string path, long offset, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return;
        }

        _files.TryGetValue(path, out var existing);
        var content = existing ?? Array.Empty<byte>();
        var end = (int)(offset + data.Length);
        if (end > content.Length)
        {
            Array.Resize(ref content, end);
        }

        data.CopyTo(content.AsSpan((int)offset));
        _files[path] = content;
    }

    private void SetLengthCore(string path, long length)
    {
        _files.TryGetValue(path, out var existing);
        var content = existing ?? Array.Empty<byte>();
        Array.Resize(ref content, (int)length);
        _files[path] = content;
    }

    private void FlushStream(long streamId)
    {
        _snapshots.Add(Clone());

        foreach (var pending in _pending)
        {
            if (pending.StreamId == streamId)
            {
                ApplyToFiles(pending.Path, pending.Offset, pending.Data);
            }
        }

        _pending.RemoveAll(pending => pending.StreamId == streamId);
        FlushCount++;
        _snapshots.Add(Clone());
    }

    private void DropPending(long streamId) => _pending.RemoveAll(pending => pending.StreamId == streamId);

    private static string TrimDirectory(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private sealed record PendingWrite(long StreamId, string Path, long Offset, byte[] Data);

    private sealed class SimulatedWriteStream : IStorageWriteStream
    {
        private readonly SimulatedCrashFileSystem _fileSystem;
        private readonly string _path;
        private readonly long _streamId;
        private long _position;

        public SimulatedWriteStream(SimulatedCrashFileSystem fileSystem, string path, long streamId)
        {
            _fileSystem = fileSystem;
            _path = path;
            _streamId = streamId;
        }

        public void Seek(long offset) => _position = offset;

        public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
        {
            if (!buffer.IsEmpty)
            {
                _fileSystem._pending.Add(new PendingWrite(_streamId, _path, _position, buffer.ToArray()));
                _position += buffer.Length;
            }

            return ValueTask.CompletedTask;
        }

        public void SetLength(long length)
        {
            _fileSystem.SetLengthCore(_path, length);
            _fileSystem.DropPending(_streamId);
        }

        public ValueTask FlushToDiskAsync(CancellationToken cancellationToken)
        {
            _fileSystem.FlushStream(_streamId);
            return ValueTask.CompletedTask;
        }

        public void Dispose() => _fileSystem.DropPending(_streamId);
    }
}

public static class CrashStateEnumerator
{
    public static async Task<CrashEnumerationReport> VerifyWorkloadAsync(byte[] payload,
        UploadStorageMutation mutation = UploadStorageMutation.None, int commitIntervalChunks = 1,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var baseRoot = Path.Combine(Path.GetTempPath(), "hc-crashenum-" + Guid.NewGuid().ToString("N"));
        var simRoot = Path.Combine(baseRoot, "store");
        var simInbox = Path.Combine(baseRoot, "inbox");
        var fileSystem = new SimulatedCrashFileSystem();
        var violations = new List<string>();
        var checkedStates = 0;
        var durableAckedOffset = 0L;
        var uploadId = string.Empty;

        async Task EvaluateAsync(IEnumerable<SimulatedCrashFileSystem> snapshots, long durableAck, bool completedAck)
        {
            foreach (var snapshot in snapshots)
            {
                checkedStates++;
                if (!InspectRawSnapshot(snapshot, simRoot, simInbox, uploadId, payload, checkedStates, violations))
                {
                    continue;
                }

                UploadStatus? status = null;
                try
                {
                    using var recovered = new UploadStore(simRoot, simInbox, commitIntervalChunks, fileSystem: snapshot);
                    status = await recovered.GetAsync(uploadId, cancellationToken);
                }
                catch (UploadException error) when (error.StatusCode == 404)
                {
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    violations.Add($"state {checkedStates}: recovery threw {error.GetType().Name}");
                    continue;
                }

                if (status is null)
                {
                    if (durableAck > 0 || completedAck)
                    {
                        violations.Add($"state {checkedStates}: durably acknowledged upload disappeared after crash");
                    }

                    continue;
                }

                if (status.State == "completed")
                {
                    var inboxHasPayload = snapshot.EnumerateFileContents(simInbox)
                        .Any(content => content.AsSpan().SequenceEqual(payload));
                    if (!inboxHasPayload)
                    {
                        violations.Add($"state {checkedStates}: completed upload has no matching inbox file");
                    }
                }
                else if (status.State == "receiving")
                {
                    var dataPath = Path.Combine(simRoot, "uploads", uploadId, "data.part");
                    var committed = status.CommittedOffset;
                    var consistent = committed >= 0 && committed <= payload.Length &&
                                     snapshot.FileExists(dataPath) &&
                                     snapshot.GetFileLength(dataPath) == committed &&
                                     snapshot.ReadAllBytes(dataPath).AsSpan(0, (int)committed)
                                         .SequenceEqual(payload.AsSpan(0, (int)committed));
                    if (!consistent)
                    {
                        violations.Add($"state {checkedStates}: receiving upload has inconsistent data.part at {committed}");
                    }
                }

                if (durableAck > 0 || completedAck)
                {
                    if (status.State == "failed")
                    {
                        violations.Add($"state {checkedStates}: durably acknowledged upload was marked failed");
                    }
                    else if (status.State != "completed" && status.CommittedOffset < durableAck)
                    {
                        violations.Add($"state {checkedStates}: committed offset regressed to {status.CommittedOffset} < {durableAck}");
                    }
                }
            }
        }

        var sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        using var store = new UploadStore(simRoot, simInbox, commitIntervalChunks, fileSystem: fileSystem, mutation: mutation);
        var created = await store.CreateAsync(NewRequestId(), "payload.bin", payload.Length, sha256, cancellationToken);
        uploadId = created.Status.UploadId;
        await EvaluateAsync(fileSystem.DrainSnapshots(), 0, completedAck: false);

        for (long offset = 0; offset < payload.Length;)
        {
            var length = (int)Math.Min(created.Status.ChunkSize, payload.Length - offset);
            using var body = new MemoryStream(payload, (int)offset, length, writable: false);
            var flushesBefore = fileSystem.FlushCount;
            var status = await store.PutChunkAsync(uploadId, offset, length, body, cancellationToken);
            await EvaluateAsync(fileSystem.DrainSnapshots(), durableAckedOffset, completedAck: false);
            if (fileSystem.FlushCount > flushesBefore)
            {
                durableAckedOffset = Math.Max(durableAckedOffset, status.CommittedOffset);
            }

            offset += length;
        }

        await store.CompleteAsync(uploadId, cancellationToken);
        await EvaluateAsync(fileSystem.DrainSnapshots(), durableAckedOffset, completedAck: false);
        await EvaluateAsync(new[] { fileSystem.Clone() }, durableAckedOffset, completedAck: true);

        return new CrashEnumerationReport(checkedStates, violations.Count, violations);
    }

    private static bool InspectRawSnapshot(SimulatedCrashFileSystem snapshot, string simRoot, string simInbox,
        string uploadId, byte[] payload, int stateIndex, List<string> violations)
    {
        var directory = Path.Combine(simRoot, "uploads", uploadId);
        var metaPath = Path.Combine(directory, "meta.json");
        if (!snapshot.FileExists(metaPath))
        {
            return true;
        }

        long committedOffset;
        string state;
        try
        {
            using var document = JsonDocument.Parse(snapshot.ReadAllBytes(metaPath));
            var root = document.RootElement;
            if (!root.TryGetProperty("state", out var stateElement) ||
                !root.TryGetProperty("committedOffset", out var offsetElement))
            {
                return true;
            }

            state = stateElement.GetString() ?? string.Empty;
            committedOffset = offsetElement.GetInt64();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            return true;
        }

        if (state != "receiving" || committedOffset <= 0 || committedOffset > payload.Length)
        {
            return true;
        }

        var dataPath = Path.Combine(directory, "data.part");
        if (snapshot.FileExists(dataPath) &&
            snapshot.GetFileLength(dataPath) >= committedOffset &&
            snapshot.ReadAllBytes(dataPath).AsSpan(0, (int)committedOffset)
                .SequenceEqual(payload.AsSpan(0, (int)committedOffset)))
        {
            return true;
        }

        if (committedOffset == payload.Length)
        {
            var relocated = snapshot.EnumerateFileContents(simInbox)
                .Any(content => content.AsSpan().SequenceEqual(payload));
            if (relocated)
            {
                return true;
            }
        }

        violations.Add($"state {stateIndex}: metadata claims committed offset {committedOffset} before matching data landed");
        return false;
    }

    private static string NewRequestId()
    {
        while (true)
        {
            var candidate = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            if (candidate[^1] is 'A' or 'Q' or 'g' or 'w')
            {
                return candidate;
            }
        }
    }
}

using System.Runtime.InteropServices;

namespace HongChuangLink.Host;

public enum UploadStorageMutation
{
    None = 0,
    OmitDataFlushBeforeMeta = 1,
    PersistMetaBeforeDataWrite = 2,
    InPlaceNonAtomicMetaWrite = 3
}

public interface IStorageWriteStream : IDisposable
{
    void Seek(long offset);

    ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken);

    void SetLength(long length);

    ValueTask FlushToDiskAsync(CancellationToken cancellationToken);
}

public interface IStorageFileSystem
{
    void CreateDirectory(string path);

    IEnumerable<string> EnumerateDirectories(string path);

    void DeleteDirectory(string path, bool recursive);

    bool FileExists(string path);

    long GetFileLength(string path);

    byte[] ReadAllBytes(string path);

    void DeleteFile(string path);

    void WriteThroughFile(string path, ReadOnlySpan<byte> bytes);

    void WriteInPlaceNonAtomic(string path, ReadOnlySpan<byte> bytes);

    void MoveFileWriteThrough(string sourcePath, string destinationPath, bool overwrite);

    long GetAvailableFreeSpace(string rootPath);

    IStorageWriteStream OpenOrCreateDataStream(string path, long preallocationSize = 0);

    Stream OpenReadStream(string path);

    void TryWriteMarkOfTheWeb(string destinationPath);
}

public sealed class PhysicalStorageFileSystem : IStorageFileSystem
{
    public static PhysicalStorageFileSystem Instance { get; } = new();

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public IEnumerable<string> EnumerateDirectories(string path) => Directory.EnumerateDirectories(path);

    public void DeleteDirectory(string path, bool recursive) => Directory.Delete(path, recursive);

    public bool FileExists(string path) => File.Exists(path);

    public long GetFileLength(string path) => new FileInfo(path).Length;

    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);

    public void DeleteFile(string path) => File.Delete(path);

    public void WriteThroughFile(string path, ReadOnlySpan<byte> bytes)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096,
            FileOptions.WriteThrough);
        stream.Write(bytes);
        stream.Flush(true);
    }

    public void WriteInPlaceNonAtomic(string path, ReadOnlySpan<byte> bytes)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
    }

    public void MoveFileWriteThrough(string sourcePath, string destinationPath, bool overwrite)
    {
        if (OperatingSystem.IsWindows())
        {
            var flags = (overwrite ? 0x1u : 0u) | 0x8u;
            if (!MoveFileExW(sourcePath, destinationPath, flags))
            {
                var error = Marshal.GetExceptionForHR(Marshal.GetHRForLastWin32Error()) as IOException
                    ?? new IOException("Failed to move the file.");
                throw error;
            }

            return;
        }

        File.Move(sourcePath, destinationPath, overwrite);
    }

    public long GetAvailableFreeSpace(string rootPath)
    {
        var drive = new DriveInfo(Path.GetPathRoot(rootPath) ?? rootPath);
        return drive.IsReady ? drive.AvailableFreeSpace : long.MaxValue;
    }

    public IStorageWriteStream OpenOrCreateDataStream(string path, long preallocationSize = 0)
    {
        if (!File.Exists(path) && preallocationSize > 0)
        {
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.ReadWrite,
                    Share = FileShare.None,
                    BufferSize = 65536,
                    Options = FileOptions.Asynchronous,
                    PreallocationSize = preallocationSize
                };
                return new StorageWriteStream(new FileStream(path, options));
            }
            catch (Exception error) when (error is IOException or ArgumentOutOfRangeException or NotSupportedException
                                           or UnauthorizedAccessException)
            {
            }
        }

        return new StorageWriteStream(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.Asynchronous));
    }

    public Stream OpenReadStream(string path) =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    public void TryWriteMarkOfTheWeb(string destinationPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var content = "[ZoneTransfer]\r\nZoneId=3\r\n"u8.ToArray();
            File.WriteAllBytes(destinationPath + ":Zone.Identifier", content);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
                                       or ArgumentException)
        {
        }
    }

#pragma warning disable SYSLIB1054
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);
#pragma warning restore SYSLIB1054

    private sealed class StorageWriteStream : IStorageWriteStream
    {
        private readonly FileStream _stream;

        public StorageWriteStream(FileStream stream) => _stream = stream;

        public void Seek(long offset) => _stream.Seek(offset, SeekOrigin.Begin);

        public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken) =>
            _stream.WriteAsync(buffer, cancellationToken);

        public void SetLength(long length) => _stream.SetLength(length);

        public async ValueTask FlushToDiskAsync(CancellationToken cancellationToken)
        {
            await _stream.FlushAsync(cancellationToken);
            _stream.Flush(true);
        }

        public void Dispose() => _stream.Dispose();
    }
}

using System.Security.Cryptography;

namespace SafeTransfer_API.Services;

public class LocalFileStorage : ILocalFileStorage
{
    private const int BufferSize = 81920;
    private readonly string _root;
    private readonly string _staging;

    public LocalFileStorage(IConfiguration configuration, IWebHostEnvironment env)
    {
        var config = configuration["Storage:RootPath"] ?? "storage";
        _root = Path.GetFullPath(config, env.ContentRootPath);
        Directory.CreateDirectory(_root);
        _staging = Path.Combine(_root, "staging");
        Directory.CreateDirectory(_staging);
    }

    public Task<string> SaveAsync(Stream stream, CancellationToken ct)
        => SaveAsync((file, token) => stream.CopyToAsync(file, token), ct);

    public async Task<string> SaveAsync(Func<Stream, CancellationToken, Task> write, CancellationToken ct)
    {
        var key = Guid.NewGuid().ToString("N") + ".rlwe";
        try
        {
            await using var file = new FileStream(PathFor(key), FileMode.CreateNew, FileAccess.Write, FileShare.None,
                BufferSize, useAsync: true);
            await write(file, ct);
        }
        catch
        {
            File.Delete(PathFor(key));
            throw;
        }
        return key;
    }

    public Task<Stream> OpenReadAsync(string storageKey, CancellationToken ct)
    {
        Stream stream = new FileStream(PathFor(storageKey), FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
            useAsync: true);
        return Task.FromResult(stream);
    }

    public Task DeleteAsync(string storageKey, CancellationToken ct)
    {
        File.Delete(PathFor(storageKey));
        return Task.CompletedTask;
    }

    private string PathFor(string storageKey)
    {
        return Path.Combine(_root, storageKey);
    }

    public async Task<byte[]> StageAsync(Guid batchId, Guid fileId, Stream content, CancellationToken ct)
    {
        var folder = StagingFolder(batchId);
        Directory.CreateDirectory(folder);
        var path = StagedPath(batchId, fileId);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                BufferSize, useAsync: true);
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await content.ReadAsync(buffer, ct)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        return hash.GetHashAndReset();
    }

    public bool IsStaged(Guid batchId, Guid fileId) => File.Exists(StagedPath(batchId, fileId));

    public Stream OpenStaged(Guid batchId, Guid fileId)
        => new FileStream(StagedPath(batchId, fileId), FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
            useAsync: true);

    public void DeleteStaged(Guid batchId)
    {
        var folder = StagingFolder(batchId);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    public IReadOnlyList<Guid> StagedBatchIds(DateTime changedBeforeUtc)
        => Directory.EnumerateDirectories(_staging)
            .Where(dir => Directory.GetLastWriteTimeUtc(dir) < changedBeforeUtc)
            .Select(dir => Path.GetFileName(dir))
            .Select(name => Guid.TryParse(name, out var id) ? id : (Guid?)null)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .ToList();

    private string StagingFolder(Guid batchId) => Path.Combine(_staging, batchId.ToString("N"));

    private string StagedPath(Guid batchId, Guid fileId) => Path.Combine(StagingFolder(batchId), fileId.ToString("N"));
}

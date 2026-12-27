using Microsoft.EntityFrameworkCore;
using SafeTransfer_API.Data;
using SafeTransfer_API.Interfaces;
using SafeTransfer_API.Models;

namespace SafeTransfer_API.Services;

public class EncryptionWorker : BackgroundService
{
    private readonly IEncryptionQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EncryptionWorker> _logger;

    public EncryptionWorker(IEncryptionQueue queue, IServiceScopeFactory scopeFactory, ILogger<EncryptionWorker> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Yield();

        try
        {
            await RecoverAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Couldn't recover batches left encrypting");
        }

        try
        {
            await foreach (var batchId in _queue.ReadAllAsync(ct))
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var files = scope.ServiceProvider.GetRequiredService<IFileService>();
                    await files.EncryptBatchAsync(batchId, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Encrypting batch {BatchId} failed", batchId);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RecoverAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<ILocalFileStorage>();

        var batches = await db.UploadBatches
            .Where(b => b.Status == BatchStatus.Encrypting)
            .Select(b => new { b.Id, FileIds = b.Files.Select(f => f.Id).ToList() })
            .ToListAsync(ct);

        foreach (var batch in batches)
        {
            var partial = await db.FileCopies
                .Where(c => c.StoredFile.BatchId == batch.Id)
                .ToListAsync(ct);
            foreach (var copy in partial)
                await storage.DeleteAsync(copy.StorageKey, CancellationToken.None);
            db.FileCopies.RemoveRange(partial);

            if (batch.FileIds.All(id => storage.IsStaged(batch.Id, id)))
            {
                _queue.Enqueue(batch.Id);
            }
            else
            {
                await db.UploadBatches.Where(b => b.Id == batch.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, BatchStatus.Failed), ct);
                storage.DeleteStaged(batch.Id);
            }
        }

        await db.SaveChangesAsync(ct);
        if (batches.Count > 0)
            _logger.LogInformation("Recovered {Count} batches left encrypting after a restart", batches.Count);
    }
}

using Microsoft.EntityFrameworkCore;
using SafeTransfer_API.Data;
using SafeTransfer_API.Models;

namespace SafeTransfer_API.Services;

public class ExpiredFileCleanupService : BackgroundService
{
    private const int ChunkSize = 100;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ExpiredFileCleanupService> _logger;
    private readonly TimeSpan _interval;

    public ExpiredFileCleanupService(IServiceScopeFactory scopeFactory, ILogger<ExpiredFileCleanupService> logger,
        IConfiguration config)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _interval = config.GetValue("Cleanup:Interval", TimeSpan.FromHours(2));
    }
    
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Yield();

        using var timer = new PeriodicTimer(_interval);
        try
        {
            do
            {
                try
                {
                    await CleanupAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Error cleaning up files");
                }
                
            }
            while (await timer.WaitForNextTickAsync(ct)) ;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task CleanupAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<ILocalFileStorage>();
        
        var now = DateTime.UtcNow;
        var deletedFiles = 0;
        var skipped = new List<Guid>();

        var deletedLinks = await DeleteExpiredLinksAsync(db, storage, now, ct);
        var deletedFailed = await DeleteFailedBatchesAsync(db, storage, now, ct);
        DeleteOrphanStaging(db, storage, now);

        while (true)
        {
            var expired = await db.StoredFiles
                .Where(f => f.ExpiresAt <= now && !skipped.Contains(f.Id))
                .OrderBy(f => f.ExpiresAt)
                .Select(f => new { f.Id, StorageKeys = f.Copies.Select(c => c.StorageKey).ToList() })
                .Take(ChunkSize)
                .ToListAsync(ct);

            if (expired.Count == 0)
                break;

            var removed = new List<Guid>();
            foreach (var f in expired)
            {
                try
                {
                    foreach (var key in f.StorageKeys)
                        await storage.DeleteAsync(key, ct);
                    removed.Add(f.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    skipped.Add(f.Id);
                    _logger.LogWarning(ex, "Could not delete file");
                }
            }

            if (removed.Count > 0)
            {
                deletedFiles += await db.StoredFiles
                    .Where(f => removed.Contains(f.Id))
                    .ExecuteDeleteAsync(ct);
            }
        }
        
        var deletedBatches = await db.UploadBatches
            .Where(b => !b.Files.Any())
            .ExecuteDeleteAsync(ct);
        
        if(deletedFiles > 0 || deletedBatches > 0 || deletedLinks > 0 || deletedFailed > 0 || skipped.Count > 0)
            _logger.LogInformation("Removed {Files} expired files, {Batches} empty batches, {Links} expired links, {Failed} failed batches and skipped {Skipped}", deletedFiles, deletedBatches, deletedLinks, deletedFailed, skipped.Count);
    }

    private async Task<int> DeleteExpiredLinksAsync(AppDbContext db, ILocalFileStorage storage, DateTime now, CancellationToken ct)
    {
        var expired = await db.ShareLinks
            .Where(l => l.ExpiresAt <= now)
            .Select(l => new { l.Id, StorageKeys = l.Copies.Select(c => c.StorageKey).ToList() })
            .ToListAsync(ct);

        var removed = new List<Guid>();
        foreach (var link in expired)
        {
            try
            {
                foreach (var key in link.StorageKeys)
                    await storage.DeleteAsync(key, ct);
                removed.Add(link.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not delete link copy");
            }
        }

        if (removed.Count == 0)
            return 0;

        await db.FileCopies.Where(c => c.ShareLinkId != null && removed.Contains(c.ShareLinkId.Value)).ExecuteDeleteAsync(ct);
        return await db.ShareLinks.Where(l => removed.Contains(l.Id)).ExecuteDeleteAsync(ct);
    }

    private async Task<int> DeleteFailedBatchesAsync(AppDbContext db, ILocalFileStorage storage, DateTime now, CancellationToken ct)
    {
        var cutoff = now.AddDays(-1);
        var failed = await db.UploadBatches
            .Where(b => b.Status == BatchStatus.Failed && b.CreatedAt <= cutoff)
            .Select(b => b.Id)
            .ToListAsync(ct);
        if (failed.Count == 0)
            return 0;

        var keys = await db.FileCopies
            .Where(c => failed.Contains(c.StoredFile.BatchId))
            .Select(c => c.StorageKey)
            .ToListAsync(ct);
        foreach (var key in keys)
            await storage.DeleteAsync(key, ct);

        await db.FileCopies.Where(c => failed.Contains(c.StoredFile.BatchId)).ExecuteDeleteAsync(ct);
        foreach (var id in failed)
            storage.DeleteStaged(id);
        return await db.UploadBatches.Where(b => failed.Contains(b.Id)).ExecuteDeleteAsync(ct);
    }

    private void DeleteOrphanStaging(AppDbContext db, ILocalFileStorage storage, DateTime now)
    {
        var staged = storage.StagedBatchIds(now.AddHours(-1));
        if (staged.Count == 0)
            return;

        var stillEncrypting = db.UploadBatches
            .Where(b => staged.Contains(b.Id) && b.Status == BatchStatus.Encrypting)
            .Select(b => b.Id)
            .ToHashSet();

        foreach (var id in staged.Where(id => !stillEncrypting.Contains(id)))
        {
            try
            {
                storage.DeleteStaged(id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not delete staging folder of batch {BatchId}", id);
            }
        }
    }
}

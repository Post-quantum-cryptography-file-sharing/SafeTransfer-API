using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SafeTransfer_API.Crypto;
using SafeTransfer_API.Data;
using SafeTransfer_API.DTOs;
using SafeTransfer_API.Interfaces;
using SafeTransfer_API.Models;

namespace SafeTransfer_API.Services;

public class FileService : IFileService
{
    private const int MaxFilesPerUpload = 20;
    private const int MaxRecipients = 30;
    private const int MaxExpiryDays = 30;

    private readonly AppDbContext _db;
    private readonly ILocalFileStorage _storage;
    private readonly IAuthService _authService;
    private readonly IEmailService _email;
    private readonly IConfiguration _config;
    private readonly ILogger<FileService> _logger;
    private readonly PrivateKeyCache _keys;

    public FileService(
        AppDbContext db,
        ILocalFileStorage storage,
        IAuthService authService,
        IEmailService email,
        IConfiguration config,
        ILogger<FileService> logger,
        PrivateKeyCache keys)
    {
        _keys = keys;
        _db = db;
        _storage = storage;
        _authService = authService;
        _email = email;
        _config = config;
        _logger = logger;
    }

    public async Task<ServiceResult<BatchResponse>> UploadAsync(string ownerId, UploadRequest request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var expiresAt = request.ExpiresAt!.Value.ToUniversalTime();

        if (expiresAt <= now)
            return ServiceResult<BatchResponse>.Invalid("The expiry date can't be in the past.");
        if (expiresAt > now.AddDays(MaxExpiryDays))
            return ServiceResult<BatchResponse>.Invalid($"Files can be kept for max {MaxExpiryDays} days.");
        if (request.Files.Count is 0 or > MaxFilesPerUpload)
            return ServiceResult<BatchResponse>.Invalid($"Too many files (max {MaxFilesPerUpload}).");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var createdAccounts = new List<TemporaryAccount>();
        var recipients = await ResolveRecipientsAsync(ownerId, request.RecipientIds, request.RecipientEmails, createdAccounts);
        if (recipients.Status != ServiceStatus.Ok)
            return ServiceResult<BatchResponse>.Invalid(recipients.Error!);

        var optimized = request.Optimized ?? _config.GetValue("Encryption:Optimized", true);
        var publicKeys = await LoadPublicKeysAsync(recipients.Value!.Append(ownerId));
        if (publicKeys is null)
            return ServiceResult<BatchResponse>.Invalid("A recipient has no encryption key yet. They need to log in once first.");

        var batch = new UploadBatch
        {
            OwnerId = ownerId,
            Title = request.Title,
            CreatedAt = now,
            ExpiresAt = expiresAt
        };

        var savedKeys = new List<string>();
        try
        {
            foreach (var file in request.Files)
            {
                byte[] hash;
                await using (var stream = file.OpenReadStream())
                    hash = await SHA256.HashDataAsync(stream, ct);

                var stored = new StoredFile
                {
                    OwnerId = ownerId,
                    OriginalFileName = CleanFileName(file.FileName),
                    ContentType = file.ContentType,
                    SizeBytes = file.Length,
                    Optimized = optimized,
                    Sha256Hash = hash,
                    UploadedAt = now,
                    ExpiresAt = expiresAt
                };

                foreach (var (userId, publicKey) in publicKeys)
                {
                    var key = await _storage.SaveAsync(async (output, token) =>
                    {
                        await using var input = file.OpenReadStream();
                        await FileHelper.EncryptAsync(publicKey, input, (int)file.Length, output, optimized, token);
                    }, ct);
                    savedKeys.Add(key);

                    stored.Copies.Add(new FileCopy
                    {
                        UserId = userId,
                        StorageKey = key,
                        EncryptedSizeBytes = FileHelper.EncryptedSize(file.Length, optimized)
                    });
                }

                batch.Files.Add(stored);
            }

            foreach (var userid in recipients.Value!)
                batch.RecipientUsers.Add(new RecipientUser { UserId = userid, AddedAt = now });

            _db.UploadBatches.Add(batch);
            await _db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            foreach (var key in savedKeys)
                await _storage.DeleteAsync(key, CancellationToken.None);
            throw;
        }

        await SendTemporaryAccountEmailsAsync(ownerId, createdAccounts);
        return await GetBatchAsync(batch.Id, ownerId);
    }

    public async Task<List<BatchResponse>> GetMyBatchesAsync(string userId)
    {
        var now = DateTime.UtcNow;
        var batches = await _db.UploadBatches
            .AsNoTracking()
            .Include(b => b.Files)
            .Include(b => b.RecipientUsers).ThenInclude(t => t.User)
            .Where(b => b.OwnerId == userId && b.ExpiresAt > now)
            .OrderByDescending(b => b.CreatedAt)
            .ToListAsync();

        return batches.Select(ToResponse).ToList();
    }

    public async Task<List<SharedBatchResponse>> GetSharedWithMeAsync(string userId)
    {
        var now = DateTime.UtcNow;
        return await _db.UploadBatches
            .AsNoTracking()
            .Where(b => b.ExpiresAt > now && b.RecipientUsers.Any(t => t.UserId == userId))
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new SharedBatchResponse(
                b.Id, b.Title, b.Owner.DisplayName, b.Owner.Email!, b.ExpiresAt,
                b.Files.Select(f => new FileResponse(f.Id, f.OriginalFileName, f.ContentType, f.SizeBytes)).ToList()))
            .ToListAsync();
    }

    public async Task<ServiceResult<BatchResponse>> GetBatchAsync(Guid batchId, string userId)
    {
        var batch = await _db.UploadBatches
            .AsNoTracking()
            .Include(b => b.Files)
            .Include(b => b.RecipientUsers).ThenInclude(t => t.User)
            .AsSplitQuery()
            .FirstOrDefaultAsync(b => b.Id == batchId);

        if (batch is null || batch.ExpiresAt <= DateTime.UtcNow) return ServiceResult<BatchResponse>.NotFound();
        if (batch.OwnerId != userId) return ServiceResult<BatchResponse>.Forbidden();

        return ServiceResult<BatchResponse>.Ok(ToResponse(batch));
    }

    public async Task<ServiceResult<BatchResponse>> AddRecipientsAsync(Guid batchId, string userId,
        RecipientRequest request)
    {
        var (batch, _) = await LoadOwnedBatchAsync(batchId, userId);

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var createdAccounts = new List<TemporaryAccount>();
        var resolved = await ResolveRecipientsAsync(userId, request.UserIds, request.Emails, createdAccounts);

        var existing = batch!.RecipientUsers.Select(t => t.UserId).ToHashSet();
        var toAdd = resolved.Value!.Where(id => !existing.Contains(id)).ToList();

        if (existing.Count + toAdd.Count > MaxRecipients)
            return ServiceResult<BatchResponse>.Invalid($"Too many files (max {MaxFilesPerUpload}).");

        var copies = await AddCopiesAsync(batch.Id, userId, toAdd);
        if (copies.Status != ServiceStatus.Ok)
            return new ServiceResult<BatchResponse>(copies.Status, null, copies.Error);

        AddTargets(batch.Id, toAdd);
        await _db.SaveChangesAsync();
        await transaction.CommitAsync();

        await SendTemporaryAccountEmailsAsync(userId, createdAccounts);
        return await GetBatchAsync(batchId, userId);
    }

    public async Task<ServiceResult<BatchResponse>> ReplaceRecipientsAsync(Guid batchId, string userId, RecipientRequest request)
    {
        var (batch, _) = await LoadOwnedBatchAsync(batchId, userId);

        await using var transaction = await _db.Database.BeginTransactionAsync();

        var createdAccounts = new List<TemporaryAccount>();
        var resolved = await ResolveRecipientsAsync(userId, request.UserIds, request.Emails, createdAccounts);
        if (resolved.Status != ServiceStatus.Ok)
            return ServiceResult<BatchResponse>.Invalid(resolved.Error!);

        var wanted = resolved.Value!.ToHashSet();
        var toRemove = batch!.RecipientUsers.Where(t => !wanted.Contains(t.UserId)).ToList();

        var existing = batch.RecipientUsers.Select(t => t.UserId).ToHashSet();
        var toAdd = wanted.Where(id => !existing.Contains(id)).ToList();
        var copies = await AddCopiesAsync(batch.Id, userId, toAdd);
        if (copies.Status != ServiceStatus.Ok)
            return new ServiceResult<BatchResponse>(copies.Status, null, copies.Error);

        _db.RecipientUsers.RemoveRange(toRemove);
        var removedKeys = await RemoveCopiesAsync(batch.Id, toRemove.Select(t => t.UserId).ToList());
        AddTargets(batch.Id, toAdd);

        await _db.SaveChangesAsync();
        await transaction.CommitAsync();
        await DeleteStoredAsync(removedKeys);

        await SendTemporaryAccountEmailsAsync(userId, createdAccounts);
        return await GetBatchAsync(batchId, userId);
    }

    public async Task<ServiceResult<BatchResponse>> RemoveRecipientsAsync(Guid batchId, Guid targetId, string userId)
    {
        var (batch, status) = await LoadOwnedBatchAsync(batchId, userId);
        if (batch is null) return new ServiceResult<BatchResponse>(status);

        var target = batch.RecipientUsers.FirstOrDefault(t => t.Id == targetId);
        if (target is null) return ServiceResult<BatchResponse>.NotFound();

        _db.RecipientUsers.Remove(target);
        var removedKeys = await RemoveCopiesAsync(batch.Id, [target.UserId]);
        await _db.SaveChangesAsync();
        await DeleteStoredAsync(removedKeys);
        return await GetBatchAsync(batchId, userId);
    }

    public async Task<ServiceResult<FileDownload>> OpenDownloadAsync(Guid fileId, string userId, CancellationToken ct)
    {
        var file = await _db.StoredFiles
            .Include(f => f.Batch).ThenInclude(b => b.RecipientUsers)
            .Include(f => f.Copies.Where(c => c.UserId == userId))
            .FirstOrDefaultAsync(f => f.Id == fileId, ct);

        if (file is null || file.ExpiresAt <= DateTime.UtcNow)
            return ServiceResult<FileDownload>.NotFound();

        var target = file.Batch.RecipientUsers.FirstOrDefault(t => t.UserId == userId);
        if (file.OwnerId != userId && target is null)
            return ServiceResult<FileDownload>.Forbidden();

        var copy = file.Copies.FirstOrDefault(c => c.UserId == userId);
        if (copy is null)
            return ServiceResult<FileDownload>.NotFound();

        var content = await OpenDecryptedAsync(file, copy, userId, ct);
        if (content is null)
            return ServiceResult<FileDownload>.KeyLocked();

        if (target is { DownloadedAt: null })
        {
            target.DownloadedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        return ServiceResult<FileDownload>.Ok(new FileDownload(content, file.ContentType, file.OriginalFileName));
    }

    private async Task<Stream?> OpenDecryptedAsync(StoredFile file, FileCopy copy, string userId, CancellationToken ct)
    {
        if (!_keys.TryGet(userId, out var privateKey))
            return null;

        var publicKey = await _db.Users
            .Where(u => u.Id == userId)
            .Select(u => u.RingLwePublicKey)
            .FirstAsync(ct);
        var key = FileHelper.ReadPrivateKey(publicKey!, privateKey);

        var temp = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        try
        {
            await using (var encrypted = await _storage.OpenReadAsync(copy.StorageKey, ct))
                await FileHelper.DecryptAsync(key, encrypted, temp, file.Optimized, ct);

            temp.Position = 0;
            var hash = await SHA256.HashDataAsync(temp, ct);
            if (!CryptographicOperations.FixedTimeEquals(hash, file.Sha256Hash))
                throw new InvalidDataException($"File {file.Id} failed the SHA-256 check after decryption.");

            temp.Position = 0;
            return temp;
        }
        catch
        {
            await temp.DisposeAsync();
            throw;
        }
    }

    private async Task<ServiceResult<bool>> AddCopiesAsync(Guid batchId, string ownerId, IReadOnlyCollection<string> userIds)
    {
        if (userIds.Count == 0)
            return ServiceResult<bool>.Ok(true);
        if (!_keys.TryGet(ownerId, out _))
            return ServiceResult<bool>.KeyLocked();

        var publicKeys = await LoadPublicKeysAsync(userIds);
        if (publicKeys is null)
            return ServiceResult<bool>.Invalid("A recipient has no encryption key yet. They need to log in once first.");
        var files = await _db.StoredFiles
            .Include(f => f.Copies.Where(c => c.UserId == ownerId))
            .Where(f => f.BatchId == batchId)
            .ToListAsync();

        var saved = new List<string>();
        try
        {
            foreach (var file in files)
            {
                await using var plain = (await OpenDecryptedAsync(file, file.Copies.Single(c => c.UserId == ownerId), ownerId, CancellationToken.None))!;
                foreach (var (userId, publicKey) in publicKeys)
                {
                    plain.Position = 0;
                    var key = await _storage.SaveAsync((output, token) =>
                        FileHelper.EncryptAsync(publicKey, plain, (int)file.SizeBytes, output, file.Optimized, token),
                        CancellationToken.None);
                    saved.Add(key);

                    _db.FileCopies.Add(new FileCopy
                    {
                        StoredFileId = file.Id,
                        UserId = userId,
                        StorageKey = key,
                        EncryptedSizeBytes = FileHelper.EncryptedSize(file.SizeBytes, file.Optimized)
                    });
                }
            }
        }
        catch
        {
            await DeleteStoredAsync(saved);
            throw;
        }

        return ServiceResult<bool>.Ok(true);
    }

    private async Task<List<string>> RemoveCopiesAsync(Guid batchId, List<string> userIds)
    {
        var copies = await _db.FileCopies
            .Where(c => c.StoredFile.BatchId == batchId && userIds.Contains(c.UserId))
            .ToListAsync();
        _db.FileCopies.RemoveRange(copies);
        return copies.Select(c => c.StorageKey).ToList();
    }

    private async Task DeleteStoredAsync(IEnumerable<string> storageKeys)
    {
        foreach (var key in storageKeys)
            await _storage.DeleteAsync(key, CancellationToken.None);
    }

    private async Task<Dictionary<string, Key>?> LoadPublicKeysAsync(IEnumerable<string> userIds)
    {
        var ids = userIds.Distinct().ToList();
        var users = await _db.Users
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.RingLwePublicKey })
            .ToListAsync();

        if (users.Count != ids.Count || users.Any(u => u.RingLwePublicKey is null))
            return null;

        return users.ToDictionary(u => u.Id, u => FileHelper.ReadPublicKey(u.RingLwePublicKey!));
    }

    private async Task<ServiceResult<List<string>>> ResolveRecipientsAsync(
        string ownerId,
        IEnumerable<string>? userIds,
        IEnumerable<string>? emails,
        List<TemporaryAccount> createdAccounts)
    {
        var ids = (userIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        var cleanEmails = (emails ?? [])
            .Select((e => e.Trim().ToLowerInvariant()))
            .Where(e => e.Length > 0)
            .Distinct()
            .ToList();

        var emailCheck = new EmailAddressAttribute();
        var invalid = cleanEmails.FirstOrDefault(e => !emailCheck.IsValid(e));
        if (invalid is not null)
            return ServiceResult<List<string>>.Invalid($"{invalid} is not a valid email address.");

        var foundIds = await _db.Users.Where(u => ids.Contains(u.Id)).Select(u => u.Id).ToListAsync();
        var normalizedEmail = cleanEmails.Select(e => e.ToUpperInvariant());
        var known = await _db.Users
            .Where(u => normalizedEmail.Contains(u.NormalizedEmail!))
            .Select(u => new { u.Id, u.NormalizedEmail })
            .ToListAsync();

        var result = new HashSet<string>(ids);
        result.UnionWith(known.Select(u => u.Id));
        result.Remove(ownerId);

        var knownEmails = known.Select(u => u.NormalizedEmail).ToHashSet();
        var newEmails = cleanEmails.Where(e => !knownEmails.Contains(e.ToUpperInvariant())).ToList();

        foreach (var email in newEmails)
        {
            var created = await _authService.CreateTemporaryAccountAsync(email);
            if (created.Status != ServiceStatus.Ok)
                return ServiceResult<List<string>>.Invalid(created.Error!);
            result.Add(created.Value!.User.Id);
            createdAccounts.Add(created.Value);
        }

        return ServiceResult<List<string>>.Ok(result.ToList());
    }

    private async Task SendTemporaryAccountEmailsAsync(string ownerId, List<TemporaryAccount> accounts)
    {
        if (accounts.Count == 0) return;

        var ownerName = await _db.Users.Where(u => u.Id == ownerId).Select(u => u.DisplayName).FirstAsync();
        var appUrl = _config["App:PublicUrl"] ?? "http://localhost:5173";

        foreach (var account in accounts)
        {
            var email = account.User.Email!;
            var (subject, html) = EmailTemplates.TemporaryAccount(ownerName, email, account.Password, appUrl);
            try
            {
                await _email.SendAsync(email, account.User.DisplayName, subject, html, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Couldn't email the temporary password to {Email}", email);
            }
        }
    }

    private void AddTargets(Guid batchId, IEnumerable<string> userIds)
    {
        var now = DateTime.UtcNow;
        foreach (var userId in userIds)
        {
            _db.RecipientUsers.Add(new RecipientUser {BatchId = batchId, UserId = userId, AddedAt = now});
        }
    }

    private async Task<(UploadBatch? batch, ServiceStatus Status)> LoadOwnedBatchAsync(Guid batchId, string userId)
    {
        var batch = _db.UploadBatches
            .Include(b => b.RecipientUsers)
            .FirstOrDefault(b => b.Id == batchId);

        if (batch is null || batch.ExpiresAt <= DateTime.UtcNow)
            return (null, ServiceStatus.NotFound);

        if (batch.OwnerId != userId)
            return (null, ServiceStatus.Forbidden);

        return (batch, ServiceStatus.Ok);
    }

    private static string CleanFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name))
            name = "file";
        return name;
    }

    private static FileResponse ToFileResponse(StoredFile f) =>
        new(f.Id, f.OriginalFileName, f.ContentType, f.SizeBytes);

    private static BatchResponse ToResponse(UploadBatch b) => new(
        b.Id, b.Title, b.CreatedAt, b.ExpiresAt,
        b.Files.Select(ToFileResponse).ToList(),
        b.RecipientUsers
            .OrderBy(t => t.AddedAt)
            .Select(t => new RecipientResponse(t.Id, t.UserId, t.User.Email!, t.User.DisplayName, t.DownloadedAt))
            .ToList());
}

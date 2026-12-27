using System.ComponentModel.DataAnnotations;
using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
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
    private const int MaxLinksPerBatch = 5;
    private const int LinkSecretBytes = 32;

    private readonly AppDbContext _db;
    private readonly ILocalFileStorage _storage;
    private readonly IAuthService _authService;
    private readonly IEmailService _email;
    private readonly IConfiguration _config;
    private readonly ILogger<FileService> _logger;
    private readonly PrivateKeyCache _keys;
    private readonly IPasswordHasher<ShareLink> _linkPasswords;
    private readonly IEncryptionQueue _queue;

    public FileService(
        AppDbContext db,
        ILocalFileStorage storage,
        IAuthService authService,
        IEmailService email,
        IConfiguration config,
        ILogger<FileService> logger,
        PrivateKeyCache keys,
        IPasswordHasher<ShareLink> linkPasswords,
        IEncryptionQueue queue)
    {
        _queue = queue;
        _keys = keys;
        _linkPasswords = linkPasswords;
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
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Title = request.Title,
            CreatedAt = now,
            ExpiresAt = expiresAt,
            Status = BatchStatus.Encrypting
        };

        ShareLink? link = null;
        string? secret = null;
        if (request.CreateLink)
        {
            (link, secret, _) = await NewShareLinkAsync(now, expiresAt, request.LinkPassword, publicKeys[ownerId]);
            batch.ShareLinks.Add(link);
        }

        try
        {
            foreach (var file in request.Files)
            {
                var stored = new StoredFile
                {
                    Id = Guid.NewGuid(),
                    OwnerId = ownerId,
                    OriginalFileName = CleanFileName(file.FileName),
                    ContentType = file.ContentType,
                    SizeBytes = file.Length,
                    Optimized = optimized,
                    UploadedAt = now,
                    ExpiresAt = expiresAt
                };

                await using (var input = file.OpenReadStream())
                    stored.Sha256Hash = await _storage.StageAsync(batch.Id, stored.Id, input, ct);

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
            _storage.DeleteStaged(batch.Id);
            throw;
        }

        _queue.Enqueue(batch.Id);

        await SendTemporaryAccountEmailsAsync(ownerId, createdAccounts);
        var response = await GetBatchAsync(batch.Id, ownerId);
        if (link is null || response.Value is null)
            return response;
        return ServiceResult<BatchResponse>.Ok(response.Value with { Link = ToCreatedLink(link, secret!) });
    }

    public async Task EncryptBatchAsync(Guid batchId, CancellationToken ct)
    {
        var batch = await _db.UploadBatches
            .Include(b => b.Files)
            .Include(b => b.RecipientUsers)
            .Include(b => b.ShareLinks)
            .AsSplitQuery()
            .FirstOrDefaultAsync(b => b.Id == batchId, ct);

        if (batch is null)
        {
            _storage.DeleteStaged(batchId);
            return;
        }
        if (batch.Status != BatchStatus.Encrypting)
            return;

        var saved = new List<string>();
        try
        {
            var userKeys = await LoadPublicKeysAsync(batch.RecipientUsers.Select(r => r.UserId).Append(batch.OwnerId))
                           ?? throw new InvalidOperationException("A reader of the batch has no public key.");

            var readers = userKeys
                .Select(p => (PublicKey: p.Value, AssignReader: (Action<FileCopy>)(c => c.UserId = p.Key)))
                .Concat(batch.ShareLinks.Select(l => (
                    PublicKey: FileHelper.ReadPublicKey(l.RingLwePublicKey!),
                    AssignReader: (Action<FileCopy>)(c => c.ShareLinkId = l.Id))))
                .ToList();

            foreach (var file in batch.Files)
            {
                foreach (var (publicKey, assignReader) in readers)
                {
                    var key = await _storage.SaveAsync(async (output, token) =>
                    {
                        await using var input = _storage.OpenStaged(batch.Id, file.Id);
                        await FileHelper.EncryptAsync(publicKey, input, (int)file.SizeBytes, output, file.Optimized, token);
                    }, ct);
                    saved.Add(key);

                    var copy = new FileCopy
                    {
                        StoredFileId = file.Id,
                        StorageKey = key,
                        EncryptedSizeBytes = FileHelper.EncryptedSize(file.SizeBytes, file.Optimized)
                    };
                    assignReader(copy);
                    _db.FileCopies.Add(copy);
                }
            }

            batch.Status = BatchStatus.Ready;
            batch.EncryptedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Encrypting batch {BatchId} failed", batchId);
            await DeleteStoredAsync(saved);
            foreach (var entry in _db.ChangeTracker.Entries<FileCopy>().Where(e => e.State == EntityState.Added).ToList())
                entry.State = EntityState.Detached;
            batch.Status = BatchStatus.Failed;
            await _db.SaveChangesAsync(CancellationToken.None);
            _storage.DeleteStaged(batch.Id);
            return;
        }

        _storage.DeleteStaged(batch.Id);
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
                b.Files.Select(f => new FileResponse(f.Id, f.OriginalFileName, f.ContentType, f.SizeBytes)).ToList(),
                b.Status.ToString()))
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

    public async Task<ServiceResult<bool>> DeleteBatchAsync(Guid batchId, string userId)
    {
        var batch = await _db.UploadBatches
            .Include(b => b.Files).ThenInclude(f => f.Copies)
            .Include(b => b.RecipientUsers)
            .Include(b => b.ShareLinks)
            .AsSplitQuery()
            .FirstOrDefaultAsync(b => b.Id == batchId);

        if (batch is null) return ServiceResult<bool>.NotFound();
        if (batch.OwnerId != userId) return ServiceResult<bool>.Forbidden();
        if (batch.Status == BatchStatus.Encrypting) return ServiceResult<bool>.StillEncrypting();

        var storageKeys = batch.Files.SelectMany(f => f.Copies).Select(c => c.StorageKey).ToList();

        _db.FileCopies.RemoveRange(batch.Files.SelectMany(f => f.Copies));
        _db.StoredFiles.RemoveRange(batch.Files);
        _db.RemoveRange(batch.RecipientUsers);
        _db.ShareLinks.RemoveRange(batch.ShareLinks);
        _db.UploadBatches.Remove(batch);
        await _db.SaveChangesAsync();

        foreach (var key in storageKeys)
        {
            try
            {
                await _storage.DeleteAsync(key, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not delete stored file {StorageKey} of batch {BatchId}", key, batchId);
            }
        }
        _storage.DeleteStaged(batchId);

        return ServiceResult<bool>.Ok(true);
    }

    public async Task<ServiceResult<BatchResponse>> AddRecipientsAsync(Guid batchId, string userId,
        RecipientRequest request)
    {
        var (batch, status) = await LoadOwnedBatchAsync(batchId, userId);
        if (batch is null) return new ServiceResult<BatchResponse>(status);
        if (batch.Status != BatchStatus.Ready) return ServiceResult<BatchResponse>.StillEncrypting();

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
        var (batch, status) = await LoadOwnedBatchAsync(batchId, userId);
        if (batch is null) return new ServiceResult<BatchResponse>(status);
        if (batch.Status != BatchStatus.Ready) return ServiceResult<BatchResponse>.StillEncrypting();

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
        if (batch.Status == BatchStatus.Encrypting) return ServiceResult<BatchResponse>.StillEncrypting();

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
        if (file.Batch.Status != BatchStatus.Ready)
            return ServiceResult<FileDownload>.StillEncrypting();

        var copy = file.Copies.FirstOrDefault(c => c.UserId == userId);
        if (copy is null)
            return ServiceResult<FileDownload>.NotFound();

        var key = await LoadUserKeyAsync(userId, ct);
        if (key is null)
            return ServiceResult<FileDownload>.KeyLocked();

        var content = await OpenDecryptedAsync(file, copy, key, ct);

        if (target is { DownloadedAt: null })
        {
            target.DownloadedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        return ServiceResult<FileDownload>.Ok(new FileDownload(content, file.ContentType, file.OriginalFileName));
    }

    public async Task<ServiceResult<CreatedLinkResponse>> CreateLinkAsync(Guid batchId, string userId, CreateLinkRequest request)
    {
        var (batch, status) = await LoadOwnedBatchAsync(batchId, userId);
        if (batch is null) return new ServiceResult<CreatedLinkResponse>(status);
        if (batch.Status != BatchStatus.Ready) return ServiceResult<CreatedLinkResponse>.StillEncrypting();

        var now = DateTime.UtcNow;
        var expiresAt = request.ExpiresAt?.ToUniversalTime() ?? batch.ExpiresAt;
        if (expiresAt <= now)
            return ServiceResult<CreatedLinkResponse>.Invalid("The expiry date can't be in the past.");
        if (expiresAt > batch.ExpiresAt)
            return ServiceResult<CreatedLinkResponse>.Invalid("A link can't last longer than its files.");
        if (await _db.ShareLinks.CountAsync(l => l.BatchId == batchId) >= MaxLinksPerBatch)
            return ServiceResult<CreatedLinkResponse>.Invalid($"Too many links (max {MaxLinksPerBatch}).");

        var ownerKey = await LoadUserKeyAsync(userId, CancellationToken.None);
        if (ownerKey is null)
            return ServiceResult<CreatedLinkResponse>.KeyLocked();

        var (link, secret, publicKey) = await NewShareLinkAsync(now, expiresAt, request.Password, ownerKey);
        link.BatchId = batch.Id;
        _db.ShareLinks.Add(link);

        var saved = await EncryptCopiesAsync(batch.Id, userId, ownerKey,
            [(publicKey, (Action<FileCopy>)(c => c.ShareLink = link))]);
        try
        {
            await _db.SaveChangesAsync();
        }
        catch
        {
            await DeleteStoredAsync(saved);
            throw;
        }

        return ServiceResult<CreatedLinkResponse>.Ok(ToCreatedLink(link, secret));
    }

    private async Task<(ShareLink Link, string Secret, Key PublicKey)> NewShareLinkAsync(DateTime now, DateTime expiresAt,
        string? password, Key ownerKey)
    {
        var (publicKey, privateKey) = FileHelper.KeyToBytes(new Key());
        var secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(LinkSecretBytes));

        var link = new ShareLink
        {
            CreatedAt = now,
            ExpiresAt = expiresAt,
            RingLwePublicKey = publicKey
        };
        PrivateKeyLock.Lock(link, privateKey, secret);
        CryptographicOperations.ZeroMemory(privateKey);
        if (!string.IsNullOrEmpty(password))
            link.PasswordHash = _linkPasswords.HashPassword(link, password);

        var secretBytes = System.Text.Encoding.ASCII.GetBytes(secret);
        using var encryptedSecret = new MemoryStream();
        await FileHelper.EncryptAsync(ownerKey, new MemoryStream(secretBytes), secretBytes.Length, encryptedSecret, true,
            CancellationToken.None);
        link.EncryptedSecret = encryptedSecret.ToArray();

        return (link, secret, FileHelper.ReadPublicKey(publicKey));
    }

    private static async Task<string?> DecryptSecretAsync(byte[]? encryptedSecret, Key ownerKey)
    {
        if (encryptedSecret is null)
            return null;

        using var secret = new MemoryStream();
        await FileHelper.DecryptAsync(ownerKey, new MemoryStream(encryptedSecret), secret, true, CancellationToken.None);
        return System.Text.Encoding.ASCII.GetString(secret.ToArray());
    }

    private static CreatedLinkResponse ToCreatedLink(ShareLink link, string secret)
        => new(link.Id, secret, link.ExpiresAt, link.PasswordHash is not null);

    public async Task<ServiceResult<List<LinkResponse>>> GetLinksAsync(Guid batchId, string userId)
    {
        var (batch, status) = await LoadOwnedBatchAsync(batchId, userId);
        if (batch is null) return new ServiceResult<List<LinkResponse>>(status);

        var ownerKey = await LoadUserKeyAsync(userId, CancellationToken.None);
        if (ownerKey is null)
            return ServiceResult<List<LinkResponse>>.KeyLocked();

        var links = await _db.ShareLinks
            .AsNoTracking()
            .Where(l => l.BatchId == batchId)
            .OrderBy(l => l.CreatedAt)
            .ToListAsync();

        var response = new List<LinkResponse>();
        foreach (var l in links)
            response.Add(new LinkResponse(l.Id, await DecryptSecretAsync(l.EncryptedSecret, ownerKey), l.CreatedAt,
                l.ExpiresAt, l.PasswordHash is not null));

        return ServiceResult<List<LinkResponse>>.Ok(response);
    }

    public async Task<ServiceResult<List<LinkResponse>>> RevokeLinkAsync(Guid batchId, Guid linkId, string userId)
    {
        var (batch, status) = await LoadOwnedBatchAsync(batchId, userId);
        if (batch is null) return new ServiceResult<List<LinkResponse>>(status);
        if (batch.Status == BatchStatus.Encrypting) return ServiceResult<List<LinkResponse>>.StillEncrypting();

        var link = await _db.ShareLinks
            .Include(l => l.Copies)
            .FirstOrDefaultAsync(l => l.Id == linkId && l.BatchId == batchId);
        if (link is null) return ServiceResult<List<LinkResponse>>.NotFound();

        var removedKeys = link.Copies.Select(c => c.StorageKey).ToList();
        _db.FileCopies.RemoveRange(link.Copies);
        _db.ShareLinks.Remove(link);
        await _db.SaveChangesAsync();
        await DeleteStoredAsync(removedKeys);

        return await GetLinksAsync(batchId, userId);
    }

    public async Task<ServiceResult<LinkInfoResponse>> GetLinkInfoAsync(Guid linkId)
    {
        var link = await _db.ShareLinks
            .AsNoTracking()
            .Include(l => l.Batch)
            .FirstOrDefaultAsync(l => l.Id == linkId);

        if (link is null || !IsActive(link))
            return ServiceResult<LinkInfoResponse>.NotFound();

        return ServiceResult<LinkInfoResponse>.Ok(new LinkInfoResponse(link.PasswordHash is not null));
    }

    public async Task<ServiceResult<LinkBatchResponse>> OpenLinkAsync(Guid linkId, OpenLinkRequest request, CancellationToken ct)
    {
        var (link, _, status) = await UnlockLinkAsync(linkId, request, ct);
        if (link is null) return new ServiceResult<LinkBatchResponse>(status, default, StatusError(status));

        var batch = await _db.UploadBatches
            .AsNoTracking()
            .Where(b => b.Id == link.BatchId)
            .Select(b => new LinkBatchResponse(b.Title, b.Owner.DisplayName,
                b.ExpiresAt < link.ExpiresAt ? b.ExpiresAt : link.ExpiresAt,
                b.Files.Select(f => new FileResponse(f.Id, f.OriginalFileName, f.ContentType, f.SizeBytes)).ToList(),
                b.Status.ToString()))
            .FirstAsync(ct);

        return ServiceResult<LinkBatchResponse>.Ok(batch);
    }

    public async Task<ServiceResult<FileDownload>> DownloadLinkFileAsync(Guid linkId, Guid fileId, OpenLinkRequest request,
        CancellationToken ct)
    {
        var (link, key, status) = await UnlockLinkAsync(linkId, request, ct);
        if (link is null) return new ServiceResult<FileDownload>(status, default, StatusError(status));
        if (link.Batch.Status != BatchStatus.Ready) return ServiceResult<FileDownload>.StillEncrypting();

        var copy = await _db.FileCopies
            .Include(c => c.StoredFile)
            .FirstOrDefaultAsync(c => c.ShareLinkId == linkId && c.StoredFileId == fileId, ct);
        if (copy is null || copy.StoredFile.ExpiresAt <= DateTime.UtcNow)
            return ServiceResult<FileDownload>.NotFound();

        var content = await OpenDecryptedAsync(copy.StoredFile, copy, key!, ct);
        return ServiceResult<FileDownload>.Ok(new FileDownload(content, copy.StoredFile.ContentType, copy.StoredFile.OriginalFileName));
    }

    private async Task<(ShareLink? Link, Key? Key, ServiceStatus Status)> UnlockLinkAsync(Guid linkId,
        OpenLinkRequest request, CancellationToken ct)
    {
        var link = await _db.ShareLinks
            .AsNoTracking()
            .Include(l => l.Batch)
            .FirstOrDefaultAsync(l => l.Id == linkId, ct);
        if (link is null || !IsActive(link) || string.IsNullOrEmpty(request.Secret))
            return (null, null, ServiceStatus.NotFound);

        byte[] privateKey;
        try
        {
            privateKey = PrivateKeyLock.Unlock(link, request.Secret);
        }
        catch (CryptographicException)
        {
            return (null, null, ServiceStatus.NotFound);
        }

        if (link.PasswordHash is not null &&
            (string.IsNullOrEmpty(request.Password) ||
             _linkPasswords.VerifyHashedPassword(link, link.PasswordHash, request.Password) == PasswordVerificationResult.Failed))
            return (null, null, ServiceStatus.WrongPassword);

        return (link, FileHelper.ReadPrivateKey(link.RingLwePublicKey!, privateKey), ServiceStatus.Ok);
    }

    private static bool IsActive(ShareLink link)
    {
        var now = DateTime.UtcNow;
        return link.ExpiresAt > now && link.Batch.ExpiresAt > now;
    }

    private static string? StatusError(ServiceStatus status)
        => status == ServiceStatus.WrongPassword ? "Wrong password." : null;

    private async Task<Key?> LoadUserKeyAsync(string userId, CancellationToken ct)
    {
        if (!_keys.TryGet(userId, out var privateKey))
            return null;

        var publicKey = await _db.Users
            .Where(u => u.Id == userId)
            .Select(u => u.RingLwePublicKey)
            .FirstAsync(ct);
        return FileHelper.ReadPrivateKey(publicKey!, privateKey);
    }

    private async Task<Stream> OpenDecryptedAsync(StoredFile file, FileCopy copy, Key key, CancellationToken ct)
    {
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

        var ownerKey = await LoadUserKeyAsync(ownerId, CancellationToken.None);
        if (ownerKey is null)
            return ServiceResult<bool>.KeyLocked();

        var publicKeys = await LoadPublicKeysAsync(userIds);
        if (publicKeys is null)
            return ServiceResult<bool>.Invalid("A recipient has no encryption key yet. They need to log in once first.");

        await EncryptCopiesAsync(batchId, ownerId, ownerKey,
            publicKeys.Select(p => (p.Value, (Action<FileCopy>)(c => c.UserId = p.Key))).ToList());
        return ServiceResult<bool>.Ok(true);
    }

    private async Task<List<string>> EncryptCopiesAsync(Guid batchId, string ownerId, Key ownerKey,
        List<(Key PublicKey, Action<FileCopy> AssignReader)> readers)
    {
        var files = await _db.StoredFiles
            .Include(f => f.Copies.Where(c => c.UserId == ownerId))
            .Where(f => f.BatchId == batchId)
            .ToListAsync();

        var saved = new List<string>();
        try
        {
            foreach (var file in files)
            {
                await using var plain = await OpenDecryptedAsync(file, file.Copies.Single(c => c.UserId == ownerId), ownerKey, CancellationToken.None);
                foreach (var (publicKey, assignReader) in readers)
                {
                    plain.Position = 0;
                    var key = await _storage.SaveAsync((output, token) =>
                        FileHelper.EncryptAsync(publicKey, plain, (int)file.SizeBytes, output, file.Optimized, token),
                        CancellationToken.None);
                    saved.Add(key);

                    var copy = new FileCopy
                    {
                        StoredFileId = file.Id,
                        StorageKey = key,
                        EncryptedSizeBytes = FileHelper.EncryptedSize(file.SizeBytes, file.Optimized)
                    };
                    assignReader(copy);
                    _db.FileCopies.Add(copy);
                }
            }
        }
        catch
        {
            await DeleteStoredAsync(saved);
            throw;
        }

        return saved;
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
            .ToList(),
        b.Status.ToString());
}

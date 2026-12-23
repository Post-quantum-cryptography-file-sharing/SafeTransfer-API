namespace SafeTransfer_API.Models;

public class FileCopy
{
    public Guid Id { get; set; }
    public Guid StoredFileId { get; set; }
    public StoredFile StoredFile { get; set; } = null!;
    public string? UserId { get; set; }
    public AppUser? User { get; set; }
    public Guid? ShareLinkId { get; set; }
    public ShareLink? ShareLink { get; set; }

    public string StorageKey { get; set; } = null!;
    public long EncryptedSizeBytes { get; set; }
}

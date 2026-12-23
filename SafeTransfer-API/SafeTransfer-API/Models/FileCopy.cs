namespace SafeTransfer_API.Models;

public class FileCopy
{
    public Guid StoredFileId { get; set; }
    public StoredFile StoredFile { get; set; } = null!;
    public string UserId { get; set; } = null!;
    public AppUser User { get; set; } = null!;

    public string StorageKey { get; set; } = null!;
    public long EncryptedSizeBytes { get; set; }
}

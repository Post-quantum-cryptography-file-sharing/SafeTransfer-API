namespace SafeTransfer_API.Models;

public class ShareLink : IKeyHolder
{
    public Guid Id { get; set; }
    public Guid BatchId { get; set; }
    public UploadBatch Batch { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public string? PasswordHash { get; set; }
    public byte[]? EncryptedSecret { get; set; }

    public byte[]? RingLwePublicKey { get; set; }
    public byte[]? KdfSalt { get; set; }
    public byte[]? KeyNonce { get; set; }
    public byte[]? KeyTag { get; set; }
    public byte[]? EncryptedPrivateKey { get; set; }

    public List<FileCopy> Copies { get; set; } = [];
}

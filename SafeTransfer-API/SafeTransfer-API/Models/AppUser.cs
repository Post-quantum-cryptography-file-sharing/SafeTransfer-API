namespace SafeTransfer_API.Models;
using Microsoft.AspNetCore.Identity;

public class AppUser : IdentityUser, IKeyHolder
{
    public string DisplayName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public byte[]? RingLwePublicKey { get; set; }
    public byte[]? KdfSalt { get; set; }
    public byte[]? KeyNonce { get; set; }
    public byte[]? KeyTag { get; set; }
    public byte[]? EncryptedPrivateKey { get; set; }
}
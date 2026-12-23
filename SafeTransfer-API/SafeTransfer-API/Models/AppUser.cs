namespace SafeTransfer_API.Models;
using Microsoft.AspNetCore.Identity;

public class AppUser : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public byte[]? RingLwePublicKey { get; set; }
    public byte[]? RingLwePrivateKey { get; set; }
}
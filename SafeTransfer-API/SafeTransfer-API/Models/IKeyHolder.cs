namespace SafeTransfer_API.Models;

public interface IKeyHolder
{
    byte[]? RingLwePublicKey { get; set; }
    byte[]? KdfSalt { get; set; }
    byte[]? KeyNonce { get; set; }
    byte[]? KeyTag { get; set; }
    byte[]? EncryptedPrivateKey { get; set; }
}

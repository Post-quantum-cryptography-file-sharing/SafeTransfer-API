using System.Security.Cryptography;
using SafeTransfer_API.Models;

namespace SafeTransfer_API.Crypto;

public static class PrivateKeyLock
{
    public const int SaltSize = 16, NonceSize = 12, TagSize = 16, KeySize = 32;
    public const int PrivateKeySize = Key.n * sizeof(ushort);
    private const int Iterations = 600_000;

    public static void Lock(IKeyHolder holder, byte[] privateKey, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var kek = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);

        var locked = new byte[privateKey.Length];
        var tag = new byte[TagSize];
        try
        {
            using var aes = new AesGcm(kek, TagSize);
            aes.Encrypt(nonce, privateKey, locked, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }

        holder.KdfSalt = salt;
        holder.KeyNonce = nonce;
        holder.KeyTag = tag;
        holder.EncryptedPrivateKey = locked;
    }

    public static byte[] Unlock(IKeyHolder holder, string password)
    {
        var kek = Rfc2898DeriveBytes.Pbkdf2(password, holder.KdfSalt!, Iterations, HashAlgorithmName.SHA256, KeySize);
        var privateKey = new byte[holder.EncryptedPrivateKey!.Length];
        try
        {
            using var aes = new AesGcm(kek, TagSize);
            aes.Decrypt(holder.KeyNonce!, holder.EncryptedPrivateKey, holder.KeyTag!, privateKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }

        return privateKey;
    }

    public static bool IsLocked(IKeyHolder holder) => holder.KdfSalt is not null;
}

namespace SafeTransfer_API.Crypto;

public class Decryption
{
    private readonly Key Key;
    private (int OriginalLength, List<(int[] c_aux, int[] c_msg)> Blocks) EncryptedFile;

    public bool Optimized { get; }

    public byte[] DecryptedBytes { get; }

    public Decryption(Key key,
        (int OriginalLength, List<(int[] c_aux, int[] c_msg)> Blocks) encryptedFile,
        bool optimized = false)
    {
        Key = key;
        EncryptedFile = encryptedFile;
        Optimized = optimized;

        var chunks = new byte[encryptedFile.Blocks.Count][];
        Parallel.For(0, chunks.Length, i =>
        {
            var bits = optimized ? decryptOptimized(encryptedFile.Blocks[i]) : decrypt(encryptedFile.Blocks[i]);
            chunks[i] = FileHelper.BitsToBytes(bits);
        });

        var bytes = new List<byte>(encryptedFile.OriginalLength);
        foreach (var chunk in chunks)
            bytes.AddRange(chunk);

        DecryptedBytes = bytes.Take(encryptedFile.OriginalLength).ToArray();
    }

    private int[] decrypt((int[] c_aux, int[] c_msg) block)
    {
        var m = DecryptMessage(block);
        return m.Select(c => dec(c)).ToArray();
    }

    private int[] decryptOptimized((int[] c_aux, int[] c_msg) block)
    {
        var m = DecryptMessage(block);

        var bits = new int[Key.n * Key.BitsPerCoefficientOptimized];
        for (var i = 0; i < Key.n; i++)
        {
            var twoBits = decOptimized(m[i]);
            bits[2 * i] = twoBits & 1;
            bits[2 * i + 1] = twoBits >> 1;
        }
        return bits;
    }

    private int[] DecryptMessage((int[] c_aux, int[] c_msg) block)
        => Key.Ntt.Inverse(PolyMath.Subtract(block.c_msg,
            Ntt.PointwiseMultiply(block.c_aux, Key.GetPrivateKey(), Key.q), Key.q));

    private int dec(int c)
    {
        if (c <= Math.Floor(Key.q / 4.0) || Key.q - Math.Floor(Key.q / 4.0) <= c)
            return 0;
        return 1;
    }

    private int decOptimized(int c)
    {
        var k = (int)Math.Round(4.0 * c / Key.q) % 4;
        return Key.Mask[k];
    }
}

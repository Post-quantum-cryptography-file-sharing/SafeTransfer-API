namespace SafeTransfer_API.Crypto;

public static class FileHelper
{
    private const int BlocksPerChunk = 64;

    private static readonly byte[] Magic = "RLWE"u8.ToArray();

    public static int[] BytesToBits(byte[] bytes)
    {
        var bits = new int[bytes.Length * 8];
        for (var i = 0; i < bytes.Length; i++)
        for (var k = 0; k < 8; k++)
            bits[i * 8 + k] = (bytes[i] >> k) & 1;
        return bits;
    }

    public static byte[] BitsToBytes(int[] bits)
    {
        if (bits.Length % 8 != 0)
            throw new ArgumentException("Number of bits must be a multiple of 8.", nameof(bits));

        var bytes = new byte[bits.Length / 8];
        for (var i = 0; i < bytes.Length; i++)
        {
            var value = 0;
            for (var k = 0; k < 8; k++)
                value |= bits[i * 8 + k] << k;
            bytes[i] = (byte)value;
        }
        return bytes;
    }

    public static List<byte[]> SplitIntoBlocks(byte[] bytes, int blockSize)
    {
        var blocks = new List<byte[]>();
        for (var offset = 0; offset < bytes.Length; offset += blockSize)
        {
            var block = new byte[blockSize];
            Array.Copy(bytes, offset, block, 0, Math.Min(blockSize, bytes.Length - offset));
            blocks.Add(block);
        }
        return blocks;
    }

    public static int BlockSize(bool optimized)
        => optimized ? Key.BytesPerBlockOptimized : Key.BytesPerBlock;

    public static long EncryptedSize(long originalLength, bool optimized)
    {
        var blockCount = (originalLength + BlockSize(optimized) - 1) / BlockSize(optimized);
        return Magic.Length + sizeof(int) + sizeof(int) + blockCount * 2 * Key.n * sizeof(ushort);
    }

    public static async Task EncryptAsync(Key key, Stream input, int originalLength, Stream output, bool optimized,
        CancellationToken ct)
    {
        var blockSize = BlockSize(optimized);

        using (var header = new MemoryStream())
        using (var writer = new BinaryWriter(header))
        {
            writer.Write(Magic);
            writer.Write(originalLength);
            writer.Write((originalLength + blockSize - 1) / blockSize);
            await output.WriteAsync(header.ToArray(), ct);
        }

        var chunk = new byte[BlocksPerChunk * blockSize];
        var remaining = originalLength;
        while (remaining > 0)
        {
            var length = Math.Min(chunk.Length, remaining);
            await input.ReadExactlyAsync(chunk.AsMemory(0, length), ct);
            remaining -= length;

            var encryption = new Encryption(key, chunk[..length], optimized);
            await output.WriteAsync(WriteBlocks(encryption.EncryptedBlocks), ct);
        }
    }

    public static async Task DecryptAsync(Key key, Stream input, Stream output, bool optimized, CancellationToken ct)
    {
        var header = new byte[Magic.Length + sizeof(int) + sizeof(int)];
        await input.ReadExactlyAsync(header, ct);

        using var headerReader = new BinaryReader(new MemoryStream(header));
        if (!headerReader.ReadBytes(Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("This is not an encrypted file.");

        var originalLength = headerReader.ReadInt32();
        var blockCount = headerReader.ReadInt32();

        var blockSize = BlockSize(optimized);
        var encryptedBlockSize = 2 * Key.n * sizeof(ushort);
        var chunk = new byte[BlocksPerChunk * encryptedBlockSize];

        var remaining = originalLength;
        for (var done = 0; done < blockCount; done += BlocksPerChunk)
        {
            var count = Math.Min(BlocksPerChunk, blockCount - done);
            await input.ReadExactlyAsync(chunk.AsMemory(0, count * encryptedBlockSize), ct);

            var length = Math.Min(count * blockSize, remaining);
            var decryption = new Decryption(key, (length, ReadBlocks(chunk, count)), optimized);
            await output.WriteAsync(decryption.DecryptedBytes, ct);
            remaining -= length;
        }
    }

    public static (byte[] PublicKey, byte[] PrivateKey) KeyToBytes(Key key)
    {
        var (t, a) = key.GetPublicKey();
        return (PolysToBytes(t, a), PolysToBytes(key.GetPrivateKey()));
    }

    public static Key ReadPublicKey(byte[] bytes)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes));
        var t = ReadPoly(reader);
        var a = ReadPoly(reader);
        return new Key(t, a);
    }

    public static Key ReadPrivateKey(byte[] publicKey, byte[] privateKey)
    {
        var (t, a) = ReadPublicKey(publicKey).GetPublicKey();
        using var reader = new BinaryReader(new MemoryStream(privateKey));
        return new Key(t, a, ReadPoly(reader));
    }

    private static byte[] PolysToBytes(params int[][] polys)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var p in polys)
        foreach (var c in p)
            writer.Write((ushort)c);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] WriteBlocks(List<(int[] c_aux, int[] c_msg)> blocks)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var (c_aux, c_msg) in blocks)
        {
            foreach (var c in c_aux) writer.Write((ushort)c);
            foreach (var c in c_msg) writer.Write((ushort)c);
        }
        writer.Flush();
        return stream.ToArray();
    }

    private static List<(int[] c_aux, int[] c_msg)> ReadBlocks(byte[] chunk, int count)
    {
        using var reader = new BinaryReader(new MemoryStream(chunk));
        var blocks = new List<(int[] c_aux, int[] c_msg)>(count);
        for (var b = 0; b < count; b++)
        {
            var c_aux = ReadPoly(reader);
            var c_msg = ReadPoly(reader);
            blocks.Add((c_aux, c_msg));
        }
        return blocks;
    }

    private static int[] ReadPoly(BinaryReader reader)
    {
        var p = new int[Key.n];
        for (var i = 0; i < Key.n; i++) p[i] = reader.ReadUInt16();
        return p;
    }
}

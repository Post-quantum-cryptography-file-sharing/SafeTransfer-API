namespace SafeTransfer_API.Crypto;

public static class PolyMath
{
    public static int[] Multiply(int[] a, int[] b, int q)
    {
        var n = a.Length;
        var acc = new long[n];
        for (var i = 0; i < n; i++)
        for (var j = 0; j < n; j++)
        {
            var prod = (long)a[i] * b[j];
            var k = i + j;
            if (k < n) acc[k] += prod;
            else acc[k - n] -= prod;
        }

        var r = new int[n];
        for (var k = 0; k < n; k++) r[k] = Mod(acc[k], q);
        return r;
    }

    public static int[] Add(int[] a, int[] b, int q)
    {
        var r = new int[a.Length];
        for (var i = 0; i < a.Length; i++) r[i] = Mod((long)a[i] + b[i], q);
        return r;
    }

    public static int[] Subtract(int[] a, int[] b, int q)
    {
        var r = new int[a.Length];
        for (var i = 0; i < a.Length; i++) r[i] = Mod((long)a[i] - b[i], q);
        return r;
    }

    public static int Mod(long x, int q)
    {
        return (int)((x % q + q) % q);
    }

    public static int Pow(long b, long e, int q)
    {
        long r = 1;
        b = Mod(b, q);
        while (e > 0)
        {
            if ((e & 1) == 1) r = r * b % q;
            b = b * b % q;
            e >>= 1;
        }
        return (int)r;
    }

    public static int Inverse(long x, int q)
    {
        return Pow(x, q - 2, q);
    }
}

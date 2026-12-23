using System.Security.Cryptography;

namespace SafeTransfer_API.Crypto;

public static class RandPoly
{
    // a := randpoly(x, degree = n-1, dense, coeffs = rand(0..q-1))
    public static int[] UniformPoly(int n, int q)
    {
        var p = new int[n];
        for (var i = 0; i < n; i++)
            p[i] = RandomNumberGenerator.GetInt32(0, q);
        return p;
    }

    // s, e, r, e_aux, e_msg := modp(randpoly(x, degree = n-1, dense, coeffs = rand(-3..3)), q)
    public static int[] FromDistribution(int n, int[] distribution)
    {
        var limit = 256 - 256 % distribution.Length;
        var p = new int[n];
        var buffer = new byte[n + n / 8];
        var filled = 0;
        while (filled < n)
        {
            RandomNumberGenerator.Fill(buffer);
            foreach (var b in buffer)
            {
                if (b >= limit) continue;
                p[filled++] = distribution[b % distribution.Length];
                if (filled == n) break;
            }
        }
        return p;
    }
}
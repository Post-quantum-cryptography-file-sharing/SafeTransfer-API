namespace SafeTransfer_API.Crypto;

public class Ntt
{
    public Ntt(int n, int q, int psi)
    {
        if (n < 2 || (n & (n - 1)) != 0)
            throw new ArgumentException("n must be a power of 2.", nameof(n));
        if (PolyMath.Pow(psi, n, q) != q - 1)
            throw new ArgumentException("psi^n must be -1 mod q.", nameof(psi));

        N = n;
        Q = q;
        Psi = psi;
        PsiInv = PolyMath.Inverse(psi, q);
        NInv = PolyMath.Inverse(n, q);

        var bits = (int)Math.Log2(n);
        PsiTab = new int[n];
        PsiInvTab = new int[n];
        for (var k = 0; k < n; k++)
        {
            var e = BitReverse(k, bits);
            PsiTab[k] = PolyMath.Pow(Psi, e, q);
            PsiInvTab[k] = PolyMath.Pow(PsiInv, e, q);
        }
    }

    public int N { get; }
    public int Q { get; }
    public int Psi { get; }
    public int PsiInv { get; }
    public int NInv { get; }
    public int[] PsiTab { get; }
    public int[] PsiInvTab { get; }

    public static int BitReverse(int k, int bits)
    {
        var r = 0;
        for (var i = 0; i < bits; i++)
        {
            r = (r << 1) | (k & 1);
            k >>= 1;
        }
        return r;
    }

    public int[] Forward(int[] input)
    {
        var a = (int[])input.Clone();
        var half = N;
        for (var blocks = 1; blocks < N; blocks *= 2)
        {
            half /= 2;
            for (var i = 0; i < blocks; i++)
            {
                var j1 = 2 * i * half;
                long s = PsiTab[blocks + i];
                for (var j = j1; j < j1 + half; j++)
                {
                    var u = a[j];
                    var v = (int)(a[j + half] * s % Q);
                    a[j] = PolyMath.Mod(u + v, Q);
                    a[j + half] = PolyMath.Mod(u - v, Q);
                }
            }
        }
        return a;
    }

    public int[] Inverse(int[] input)
    {
        var a = (int[])input.Clone();
        var half = 1;
        for (var blocks = N; blocks > 1; blocks /= 2)
        {
            var hb = blocks / 2;
            var j1 = 0;
            for (var i = 0; i < hb; i++)
            {
                long s = PsiInvTab[hb + i];
                for (var j = j1; j < j1 + half; j++)
                {
                    var u = a[j];
                    var v = a[j + half];
                    a[j] = PolyMath.Mod(u + v, Q);
                    a[j + half] = (int)(PolyMath.Mod(u - v, Q) * s % Q);
                }
                j1 += 2 * half;
            }
            half *= 2;
        }

        for (var j = 0; j < N; j++) a[j] = (int)((long)a[j] * NInv % Q);
        return a;
    }

    public static int[] PointwiseMultiply(int[] a, int[] b, int q)
    {
        var r = new int[a.Length];
        for (var j = 0; j < a.Length; j++) r[j] = (int)((long)a[j] * b[j] % q);
        return r;
    }

    public int[] Multiply(int[] g, int[] h)
    {
        return Inverse(PointwiseMultiply(Forward(g), Forward(h), Q));
    }
}

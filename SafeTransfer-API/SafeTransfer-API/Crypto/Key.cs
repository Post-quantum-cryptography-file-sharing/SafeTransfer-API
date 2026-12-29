namespace SafeTransfer_API.Crypto;

public class Key
{
    public const int n = 1024;
    public const int q = 12289;
    public const int psi = 7;

    public static readonly Ntt Ntt = new(n, q, psi);

    public const int BytesPerBlock = n / 8;

    public const int BitsPerCoefficientOptimized = 2;
    public const int BytesPerBlockOptimized = n * BitsPerCoefficientOptimized / 8;
    
    public static readonly int[] Mask = { 0b00, 0b01, 0b11, 0b10 };

    public static readonly int[] GaussianDistribution = Enumerable.Range(-3, 7).Select(c => PolyMath.Mod(c, q)).ToArray();

    public Key()
    {
        a = RandPoly.UniformPoly(n, q);
        s = Ntt.Forward(RandPoly.FromDistribution(n, GaussianDistribution));
        e = Ntt.Forward(RandPoly.FromDistribution(n, GaussianDistribution));
        t = PolyMath.Add(Ntt.PointwiseMultiply(a, s, q), e, q);
    }

    public Key(int[] t, int[] a, int[]? s = null)
    {
        this.t = t;
        this.a = a;
        this.s = s ?? [];
        e = [];
    }

    private int[] a { get; }
    private int[] s { get; }
    private int[] e { get; }
    private int[] t { get; }

    public (int[] t, int[] a) GetPublicKey()
    {
        return (t, a);
    }

    public int[] GetPrivateKey()
    {
        return s;
    }
}
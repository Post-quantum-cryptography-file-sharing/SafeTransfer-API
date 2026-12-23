using Microsoft.Extensions.Caching.Memory;

namespace SafeTransfer_API.Services;

public class PrivateKeyCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private readonly IMemoryCache _cache;

    public PrivateKeyCache(IMemoryCache cache)
    {
        _cache = cache;
    }

    public void Store(string userId, byte[] privateKey)
        => _cache.Set(CacheKey(userId), privateKey, new MemoryCacheEntryOptions { SlidingExpiration = Lifetime });

    public bool TryGet(string userId, out byte[] privateKey)
        => _cache.TryGetValue(CacheKey(userId), out privateKey!);

    public void Remove(string userId)
        => _cache.Remove(CacheKey(userId));

    private static string CacheKey(string userId) => $"private-key:{userId}";
}

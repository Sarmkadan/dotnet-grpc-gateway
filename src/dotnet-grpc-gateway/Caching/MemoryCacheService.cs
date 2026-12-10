#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using DotNetGrpcGateway.Utilities;

namespace DotNetGrpcGateway.Caching;

/// <summary>
/// In-memory cache service implementation using IMemoryCache.
/// Provides thread-safe caching with expiration and statistics tracking.
/// </summary>
public class MemoryCacheService : ICacheService
{
    private readonly IMemoryCache _cache;
    private readonly ILogger<MemoryCacheService> _logger;
    private readonly ConcurrentDictionary<string, CacheEntryMetadata> _metadata = new();

    private long _hitCount = 0;
    private long _missCount = 0;

    public MemoryCacheService(IMemoryCache cache, ILogger<MemoryCacheService> logger)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task<T?> GetAsync<T>(string key)
    {
        if (string.IsNullOrEmpty(key))
            return Task.FromResult<T?>(default);

        return Task.FromResult(Get<T>(key));
    }

    public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("Cache key cannot be null or empty", nameof(key));

        Set(key, value, expiration);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key)
    {
        if (string.IsNullOrEmpty(key))
            return Task.CompletedTask;

        Remove(key);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string key)
    {
        if (string.IsNullOrEmpty(key))
            return Task.FromResult(false);

        return Task.FromResult(_cache.TryGetValue(key, out _));
    }

    public Task ClearAsync()
    {
        // IMemoryCache has no built-in Clear, so evict every key tracked in metadata.
        foreach (var key in _metadata.Keys)
        {
            _cache.Remove(key);
            _metadata.TryRemove(key, out _);
        }

        Interlocked.Exchange(ref _hitCount, 0);
        Interlocked.Exchange(ref _missCount, 0);
        _logger.LogInformation("Cache cleared");
        return Task.CompletedTask;
    }

    public Task<CacheStatistics> GetStatisticsAsync()
    {
        var (entryCount, sizeBytes) = MeasureEntries();

        return Task.FromResult(new CacheStatistics
        {
            HitCount = _hitCount,
            MissCount = _missCount,
            EntryCount = entryCount,
            ApproximateSizeBytes = sizeBytes
        });
    }

    private T? Get<T>(string key)
    {
        try
        {
            if (_cache.TryGetValue(key, out var value))
            {
                Interlocked.Increment(ref _hitCount);
                _logger.LogDebug("Cache hit for key: {Key}", StringUtility.MaskSensitiveData(key));
                return (T?)value;
            }

            Interlocked.Increment(ref _missCount);
            _logger.LogDebug("Cache miss for key: {Key}", StringUtility.MaskSensitiveData(key));
            return default;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving from cache: {Key}", StringUtility.MaskSensitiveData(key));
            return default;
        }
    }

    private void Set<T>(string key, T value, TimeSpan? expiration)
    {
        try
        {
            var cacheOptions = new MemoryCacheEntryOptions();

            if (expiration.HasValue && expiration.Value > TimeSpan.Zero)
            {
                cacheOptions.SetAbsoluteExpiration(expiration.Value);
            }
            else
            {
                // Default 5-minute expiration if not specified
                cacheOptions.SetAbsoluteExpiration(TimeSpan.FromMinutes(5));
            }

            // The metadata instance identifies this specific entry. The eviction callback removes it
            // only while it is still the current one, so a newer Set for the same key is never dropped.
            var metadata = new CacheEntryMetadata { CreatedAt = DateTime.UtcNow };
            cacheOptions.RegisterPostEvictionCallback((_, _, _, _) =>
                _metadata.TryRemove(new KeyValuePair<string, CacheEntryMetadata>(key, metadata)));

            _metadata[key] = metadata;
            _cache.Set(key, value, cacheOptions);

            _logger.LogDebug("Cache set for key: {Key}, Expiration: {Expiration}",
                StringUtility.MaskSensitiveData(key), expiration?.ToString() ?? "default");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting cache: {Key}", StringUtility.MaskSensitiveData(key));
        }
    }

    private void Remove(string key)
    {
        try
        {
            _cache.Remove(key);
            _metadata.TryRemove(key, out _);
            _logger.LogDebug("Cache entry removed: {Key}", StringUtility.MaskSensitiveData(key));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing from cache: {Key}", StringUtility.MaskSensitiveData(key));
        }
    }

    /// <summary>
    /// Counts live entries and estimates their size from the values currently in the cache.
    /// Sizes are computed here rather than on Set so that the hot write path does not serialize values.
    /// </summary>
    private (int EntryCount, long SizeBytes) MeasureEntries()
    {
        var entryCount = 0;
        long sizeBytes = 0;

        foreach (var (key, metadata) in _metadata)
        {
            // Read the cache directly rather than through Get<T>, so statistics do not count as hits or misses.
            if (_cache.TryGetValue(key, out var value))
            {
                entryCount++;
                sizeBytes += EstimateSize(value);
            }
            else
            {
                // Expired or evicted entry whose metadata has not been removed yet.
                _metadata.TryRemove(new KeyValuePair<string, CacheEntryMetadata>(key, metadata));
            }
        }

        return (entryCount, sizeBytes);
    }

    private static long EstimateSize(object? value)
    {
        if (value is null)
            return 0;

        // Rough estimation of object size in bytes.
        // Marshal.SizeOf throws for arbitrary managed types, so only handle
        // shapes that can be measured safely and fall back to a serialized length.
        switch (value)
        {
            case string s:
                return s.Length * 2; // UTF-16
            case byte[] b:
                return b.Length;
            case bool:
                return sizeof(bool);
            case char:
                return sizeof(char);
            case byte or sbyte:
                return sizeof(byte);
            case short or ushort:
                return sizeof(short);
            case int or uint or float:
                return sizeof(int);
            case long or ulong or double or DateTime or TimeSpan:
                return sizeof(long);
            case decimal or Guid:
                return sizeof(decimal);
        }

        try
        {
            return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, value.GetType()).Length;
        }
        catch (Exception)
        {
            // Non-serializable object graph; use a conservative fixed estimate.
            return IntPtr.Size * 8;
        }
    }

    private class CacheEntryMetadata
    {
        public DateTime CreatedAt { get; set; }
    }
}

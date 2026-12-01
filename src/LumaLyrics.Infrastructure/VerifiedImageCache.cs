using System.Collections.Concurrent;

namespace LumaLyrics.Infrastructure;

internal static class VerifiedImageCache
{
    const int Capacity = 4096;
    static readonly ConcurrentDictionary<Key, byte> verified = new();
    static readonly object writeGate = new();

    readonly record struct Key(string Path, long Length, long LastWriteUtcTicks, string ExpectedHash, int ExpectedWidth, int ExpectedHeight)
    {
        public bool Equals(Key other) =>
            StringComparer.OrdinalIgnoreCase.Equals(Path, other.Path) &&
            Length == other.Length && LastWriteUtcTicks == other.LastWriteUtcTicks &&
            StringComparer.OrdinalIgnoreCase.Equals(ExpectedHash, other.ExpectedHash) &&
            ExpectedWidth == other.ExpectedWidth && ExpectedHeight == other.ExpectedHeight;

        public override int GetHashCode() => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(Path), Length, LastWriteUtcTicks,
            StringComparer.OrdinalIgnoreCase.GetHashCode(ExpectedHash), ExpectedWidth, ExpectedHeight);
    }

    internal static bool IsVerified(string fullPath, long length, long lastWriteUtcTicks, string? expectedHash, int expectedWidth, int expectedHeight) =>
        verified.ContainsKey(new(fullPath, length, lastWriteUtcTicks, expectedHash ?? "", expectedWidth, expectedHeight));

    internal static void MarkVerified(string fullPath, long length, long lastWriteUtcTicks, string? expectedHash, int expectedWidth, int expectedHeight)
    {
        var key = new Key(fullPath, length, lastWriteUtcTicks, expectedHash ?? "", expectedWidth, expectedHeight);
        lock (writeGate)
        {
            if (!verified.TryAdd(key, 1) || verified.Count <= Capacity) return;
            verified.Clear();
            verified.TryAdd(key, 1);
        }
    }
}

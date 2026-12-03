using System.Collections.Concurrent;

namespace LumaLyrics.Infrastructure;

internal static class VerifiedImageCache
{
    const int Capacity = 4096;
    static readonly ConcurrentDictionary<Key, byte> verified = new();
    static readonly object writeGate = new();

    readonly record struct Key(string Path, long Length, long LastWriteUtcTicks, int ExpectedWidth, int ExpectedHeight)
    {
        public bool Equals(Key other) =>
            StringComparer.OrdinalIgnoreCase.Equals(Path, other.Path) &&
            Length == other.Length && LastWriteUtcTicks == other.LastWriteUtcTicks &&
            ExpectedWidth == other.ExpectedWidth && ExpectedHeight == other.ExpectedHeight;

        public override int GetHashCode() => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(Path), Length, LastWriteUtcTicks,
            ExpectedWidth, ExpectedHeight);
    }

    internal static bool IsVerified(string fullPath, long length, long lastWriteUtcTicks, int expectedWidth, int expectedHeight) =>
        verified.ContainsKey(new(fullPath, length, lastWriteUtcTicks, expectedWidth, expectedHeight));

    internal static void MarkVerified(string fullPath, long length, long lastWriteUtcTicks, int expectedWidth, int expectedHeight)
    {
        var key = new Key(fullPath, length, lastWriteUtcTicks, expectedWidth, expectedHeight);
        lock (writeGate)
        {
            if (!verified.TryAdd(key, 1) || verified.Count <= Capacity) return;
            verified.Clear();
            verified.TryAdd(key, 1);
        }
    }
}

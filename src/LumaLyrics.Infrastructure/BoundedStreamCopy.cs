using System.Buffers;

namespace LumaLyrics.Infrastructure;

public static class BoundedStreamCopy
{
    public static async Task<long> CopyAsync(Stream input, Stream output, long maximumBytes,
        long bytesAlreadyWritten = 0, CancellationToken token = default)
    {
        if (bytesAlreadyWritten < 0 || bytesAlreadyWritten > maximumBytes)
            throw new InvalidDataException("导入文件超过大小上限。");
        const int block = 64 * 1024;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(block);
        try
        {
            long total = bytesAlreadyWritten;
            int count;
            while ((count = await input.ReadAsync(buffer.AsMemory(0, block), token).ConfigureAwait(false)) > 0)
            {
                if (count > maximumBytes - total) throw new InvalidDataException("导入文件超过大小上限。");
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                total += count;
            }
            token.ThrowIfCancellationRequested();
            return total;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}

public static class MusicDbInput
{
    public static async Task<byte[]> ReadAsync(Stream input, int maximumBytes, CancellationToken token = default,
        string? temporaryDirectory = null)
    {
        if (input.CanSeek)
            return await ReadKnownLengthAsync(input, maximumBytes, token).ConfigureAwait(false);

        // Pipes from Android document providers do not expose a reliable length.
        // Stage privately with a hard limit, then allocate exactly once for the existing parser.
        string path = Path.Combine(temporaryDirectory ?? Path.GetTempPath(), $"musicdb-{Guid.NewGuid():N}.tmp");
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        await BoundedStreamCopy.CopyAsync(input, file, maximumBytes, token: token).ConfigureAwait(false);
        file.Position = 0;
        return await ReadKnownLengthAsync(file, maximumBytes, token).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadKnownLengthAsync(Stream input, int maximumBytes, CancellationToken token)
    {
        long length = input.Length - input.Position;
        if (length < 0 || length > maximumBytes) throw new InvalidDataException("资料库文件超过 256 MiB。");
        token.ThrowIfCancellationRequested();
        var bytes = new byte[(int)length];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        byte[] extra = new byte[1];
        if (await input.ReadAsync(extra, token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("资料库正在更新或格式不受支持，稍后自动重试。");
        return bytes;
    }
}

public static class ImportedFontFiles
{
    private static readonly object Gate = new();

    // Caller validates the temporary font and sanitizes the stem/extension. Exact bytes
    // and original candidate ID are the identity; identical bytes under another name
    // must not silently redirect existing font preferences.
    public static string Publish(string temporary, string directory, string stem, string extension, CancellationToken token = default)
    {
        lock (Gate)
        {
            for (int suffix = 1; ; suffix++)
            {
                token.ThrowIfCancellationRequested();
                string id = stem + extension;
                if (suffix > 1)
                    id = stem.EndsWith("-VF", StringComparison.OrdinalIgnoreCase)
                        ? $"{stem[..^3]} ({suffix}){stem[^3..]}{extension}" : $"{stem} ({suffix}){extension}";
                string target = Path.Combine(directory, id);
                try { File.Move(temporary, target); return id; }
                catch (IOException) when (File.Exists(target))
                {
                    if (SameContents(temporary, target, token)) return id;
                }
            }
        }
    }

    private static bool SameContents(string first, string second, CancellationToken token)
    {
        using var a = File.OpenRead(first);
        using var b = File.OpenRead(second);
        if (a.Length != b.Length) return false;
        const int block = 65536;
        byte[] left = ArrayPool<byte>.Shared.Rent(block), right = ArrayPool<byte>.Shared.Rent(block);
        try
        {
            int ar;
            while ((ar = a.ReadAtLeast(left.AsSpan(0, block), block, false)) > 0)
            {
                token.ThrowIfCancellationRequested();
                int br = b.ReadAtLeast(right.AsSpan(0, block), block, false);
                if (ar != br || !left.AsSpan(0, ar).SequenceEqual(right.AsSpan(0, br))) return false;
            }
            return b.ReadByte() < 0;
        }
        finally { ArrayPool<byte>.Shared.Return(left); ArrayPool<byte>.Shared.Return(right); }
    }
}
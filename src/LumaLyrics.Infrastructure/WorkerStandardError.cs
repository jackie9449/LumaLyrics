using System.Text;

namespace LumaLyrics.Infrastructure;

internal static class WorkerStandardError
{
    const int MaxBytes = 4096;

    internal static async Task<string> DrainAsync(Stream stream, CancellationToken token)
    {
        byte[] tail = new byte[MaxBytes], chunk = new byte[MaxBytes];
        int length = 0;
        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) != 0)
            {
                int keep = Math.Min(length, MaxBytes - read);
                Buffer.BlockCopy(tail, length - keep, tail, 0, keep);
                Buffer.BlockCopy(chunk, 0, tail, keep, read);
                length = keep + read;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException ||
                                   ex is OperationCanceledException && token.IsCancellationRequested) { }

        if (length == 0) return "empty";
        // Third-party tracebacks may echo worker input, translated output or credentials.
        // Retain only recognized Python diagnostic labels from the bounded UTF-8 tail.
        var labels = new List<string>();
        foreach (string line in Encoding.UTF8.GetString(tail, 0, length).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = line.IndexOf(':');
            string label = (colon < 0 ? line : line[..colon]).Trim();
            if (label is "Traceback (most recent call last)" or "RuntimeError" or "ValueError" or
                "ImportError" or "ModuleNotFoundError" or "MemoryError" or "OSError" or "FileNotFoundError" or
                "PermissionError" or "KeyError" or "TypeError" or "OverflowError" or "UnicodeError" or
                "AttributeError" or "IndexError" or "JSONDecodeError" or "AssertionError")
            {
                if (!labels.Contains(label)) labels.Add(label);
            }
        }
        return labels.Count == 0 ? "redacted" : string.Join(" | ", labels);
    }
}

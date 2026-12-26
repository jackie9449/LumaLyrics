using System.Text.Json;
namespace LumaLyrics.Infrastructure;

// Android settings saves include explicit commits of previously unpersisted
// slider drafts. Compare the durable JSON, not the preceding in-memory record.
public sealed class AtomicSettingsWriter
{
    private readonly object gate = new();
    private byte[]? saved;
    private string? savedPath;
    private DateTime savedWriteTime;

    public bool Write<T>(string path, T value)
    {
        lock (gate)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
            if (savedPath == path && saved is not null && bytes.AsSpan().SequenceEqual(saved)
                && File.Exists(path) && File.GetLastWriteTimeUtc(path) == savedWriteTime)
                return false;
            var temporary = path + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite:true);
            savedWriteTime = File.GetLastWriteTimeUtc(path);
            savedPath = path;
            saved = bytes;
            return true;
        }
    }
}

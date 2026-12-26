using LumaLyrics.Infrastructure;

namespace LumaLyrics.Infrastructure.Tests;

public sealed class AndroidImportPerformanceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "Luma-import-" + Guid.NewGuid().ToString("N"));

    public AndroidImportPerformanceTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task ExactLimitAndOffsetCopyPreserveEveryByte()
    {
        var bytes = Enumerable.Range(0, 150000).Select(i => (byte)(i % 251)).ToArray();
        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        await output.WriteAsync(new byte[] { 1, 2, 3 });
        Assert.Equal(bytes.Length + 3, await BoundedStreamCopy.CopyAsync(input, output, bytes.Length + 3, 3));
        Assert.Equal(bytes, output.ToArray()[3..]);
    }

    [Fact]
    public async Task OversizeCopyNeverWritesPastLimitAndCancellationPropagates()
    {
        using var output = new MemoryStream();
        using var input = new MemoryStream(new byte[100000]);
        await Assert.ThrowsAsync<InvalidDataException>(() => BoundedStreamCopy.CopyAsync(input, output, 50000));
        Assert.True(output.Length <= 50000);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BoundedStreamCopy.CopyAsync(input, output, 200000, token: cts.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MusicDbKeepsParserBytesMetadataAndPlaylists(bool seekable)
    {
        var bytes = LibraryTests.Library();
        using Stream input = seekable ? new MemoryStream(bytes) : new PipeStream(bytes);
        var actual = await MusicDbInput.ReadAsync(input, bytes.Length, temporaryDirectory: root);
        Assert.Equal(bytes, actual);
        var parser = new AppleMusicLibraryReader();
        var original = parser.Parse(bytes);
        var result = parser.Parse(actual);
        Assert.Equal(original.SourceHash, result.SourceHash);
        Assert.Equal(original.StoredTrackCount, result.StoredTrackCount);
        Assert.Equal(original.Tracks, result.Tracks);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(original.Playlists),
            System.Text.Json.JsonSerializer.Serialize(result.Playlists));
        Assert.Empty(Directory.GetFiles(root));
    }

    [Fact]
    public async Task MusicDbPipeBoundAndCancellationCleanTemporaryFile()
    {
        using var input = new PipeStream(new byte[100000]);
        await Assert.ThrowsAsync<InvalidDataException>(() => MusicDbInput.ReadAsync(input, 50000, temporaryDirectory: root));
        Assert.Empty(Directory.GetFiles(root));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MusicDbInput.ReadAsync(input, 200000, cts.Token, root));
        Assert.Empty(Directory.GetFiles(root));
    }

    [Fact]
    public async Task ConcurrentIdenticalFontImportsPublishOnlyOneFile()
    {
        byte[] bytes = new byte[130000];
        var paths = Enumerable.Range(0, 16).Select(i => Path.Combine(root, i + ".tmp")).ToArray();
        foreach (var p in paths) await File.WriteAllBytesAsync(p, bytes);
        var ids = await Task.WhenAll(paths.Select(p => Task.Run(() => ImportedFontFiles.Publish(p, root, "Example-VF", ".ttf"))));
        Assert.All(ids, id => Assert.Equal("Example-VF.ttf", id));
        Assert.Single(Directory.GetFiles(root, "*.ttf"));
    }

    [Fact]
    public void FontCollisionPreservesDistinctBytesNamesAndVariableSuffix()
    {
        string Publish(string name, byte content)
        {
            string file = Path.Combine(root, Guid.NewGuid() + ".tmp");
            File.WriteAllBytes(file, new[] { content });
            try { return ImportedFontFiles.Publish(file, root, name, ".ttf"); }
            finally { File.Delete(file); }
        }
        Assert.Equal("Example-VF.ttf", Publish("Example-VF", 1));
        Assert.Equal("Example (2)-VF.ttf", Publish("Example-VF", 2));
        Assert.Equal("Example (2)-VF.ttf", Publish("Example-VF", 2));
        Assert.Equal("Other.ttf", Publish("Other", 1));
        Assert.Equal(new byte[]{1}, File.ReadAllBytes(Path.Combine(root, "Example-VF.ttf")));
        Assert.Equal(new byte[]{2}, File.ReadAllBytes(Path.Combine(root, "Example (2)-VF.ttf")));
    }

    private sealed class PipeStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
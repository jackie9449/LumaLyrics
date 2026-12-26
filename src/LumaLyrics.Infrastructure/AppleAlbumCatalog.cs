using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public sealed record AlbumCatalogResult(long AlbumId, string Name, string Artist, IReadOnlyList<Track> Tracks);

public sealed class AppleAlbumCatalog(HttpMessageHandler? handler = null, AppLog? log = null) : IDisposable
{
    private readonly AppleReleaseCatalog catalog = new(handler, log);

    public async Task<AlbumCatalogResult?> FindAlbumAsync(Track track, CancellationToken token)
    {
        var album = await catalog.FindVerifiedAlbumAsync(track, token);
        return album is null ? null : new(album.Id, album.Name, album.Artist, album.Songs.Select(s => s.Track).ToArray());
    }

    public void Dispose() => catalog.Dispose();
}

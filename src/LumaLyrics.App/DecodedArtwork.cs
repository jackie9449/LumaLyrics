using System.IO;
using System.Windows.Media.Imaging;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

internal readonly record struct DecodedArtwork(BitmapImage? Image, ArtworkPalette? Palette)
{
    public static readonly DecodedArtwork Empty = default;

    public static DecodedArtwork Decode(byte[]? bytes, Action<string, Exception>? onWarn = null)
    {
        if (bytes is null or { Length: 0 }) return Empty;

        BitmapImage image;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            int width = frame.PixelWidth, height = frame.PixelHeight;
            stream.Position = 0;
            image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (width >= height && width > 1024) image.DecodePixelWidth = 1024;
            else if (height > 1024) image.DecodePixelHeight = 1024;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
        }
        catch (Exception ex)
        {
            onWarn?.Invoke("Could not decode cover image", ex);
            return Empty;
        }

        try { return new(image, ArtworkPaletteSampler.Extract(image)); }
        catch (Exception ex)
        {
            onWarn?.Invoke("Could not derive cover palette", ex);
            return new(image, null);
        }
    }
}

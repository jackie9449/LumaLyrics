using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LumaLyrics.Core;
namespace LumaLyrics.App;

public partial class MainWindow
{
    async Task VerifyRuntimePerformanceAsync(string directory,Dictionary<string,object?> checks)
    {
        byte[] Picture(int width,int height)
        {
            var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,new byte[width*height*4],width*4);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var stream=new MemoryStream();encoder.Save(stream);return stream.ToArray();
        }
        SetArtwork(Picture(4096,4096));
        checks["performance.largeCoverBounded"]=Artwork.Source is BitmapImage{PixelWidth:1024,PixelHeight:1024,IsFrozen:true};
        checks["performance.largeCoverPixelBytes"]=1024*1024*4;
        SetArtwork(Picture(48,24));checks["performance.smallCoverNotUpscaled"]=Artwork.Source is BitmapImage{PixelWidth:48,PixelHeight:24};
        SetArtwork(Picture(64,4096));checks["performance.tallCoverBounded"]=Artwork.Source is BitmapImage tall && tall.PixelWidth<=1024 && tall.PixelHeight<=1024;
        var thumbnail=new MusicLibraryView.ThumbnailCache(360);string first="";
        var bytes=Picture(400,400);
        for(int i=0;i<48;i++)
        {
            string file=Path.Combine(directory,$"original-cover-{i}.img");File.WriteAllBytes(file,bytes);if(i==0)first=file;
            checks[$"performance.thumbnail{i}Decoded"]=thumbnail.Get(file) is BitmapImage{PixelWidth:360,IsFrozen:true};
        }
        checks["performance.thumbnailBudget"]=thumbnail.Count<=32;
        checks["performance.evictedCoverReloads"]=thumbnail.Get(first) is BitmapImage{PixelWidth:360};
        thumbnail.Clear();checks["performance.thumbnailClear"]=thumbnail.Count==0;
        var track=new Track("Own performance lines","Own artist","Own album",180000);
        string TimedLines(Func<int,string> line)=>string.Join("\n",Enumerable.Range(0,80).Select(i=>$"[00:{i/2:00}.{i%2*500:000}]{line(i)}"));
        string original=TimedLines(i=>i==10?string.Join(" ",Enumerable.Repeat("We carry our light beside the sea.",8)):$"Own light beside the sea {i}");
        bool reduce=settings.ReduceMotion, overlayAnimations=settings.OverlayAnimations, translations=settings.ShowChineseTranslation;
        try
        {
            settings.ReduceMotion=true;
            coordinator.Import(track,original,"Own fixture",false);
            coordinator.ImportChineseTranslation(TimedLines(i=>$"我们沿着海岸带着微光前行 {i}"));
            coordinator.SetTranslationVisibility(true);
            await coordinator.RefreshArtworkAsync();
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            StyleLyricLines(-1,10);LyricLines.UpdateLayout();
            var untouched=lyricBlocks[50].Foreground;
            double DownstreamY()=>lyricBlocks[12].TranslatePoint(new Point(),LyricLines).Y;
            double before=DownstreamY(),wrapHeight=lyricBlocks[10].ActualHeight;
            StyleLyricLines(10,11);LyricLines.UpdateLayout();
            checks["performance.zeroLayoutJumpOnLineChange"]=wrapHeight>lyricBlocks[10].LineHeight && wrapHeight==lyricBlocks[10].ActualHeight && Math.Abs(DownstreamY()-before)<.5;
            checks["performance.onlyAffectedRowsRestyled"]=ReferenceEquals(untouched,lyricBlocks[50].Foreground);
            bool Highlight(int i,string resource)=>((SolidColorBrush)lyricBlocks[i].Foreground).Color==((SolidColorBrush)FindResource(resource)).Color;
            checks["performance.oldHighlightCleared"]=lyricBlocks[10].RenderTransform is ScaleTransform {ScaleX:<1} && Highlight(10,"MutedBrush");
            checks["performance.newHighlightApplied"]=lyricBlocks[11].RenderTransform is ScaleTransform {ScaleX:1} && Highlight(11,"TextBrush");
            StyleLyricLines(-1,11);checks["performance.fullThemeRefreshRetained"]=!ReferenceEquals(untouched,lyricBlocks[50].Foreground);
            if(SystemParameters.ClientAreaAnimation)
            {
                settings.ReduceMotion=false;settings.OverlayAnimations=false;
                static bool Moving(TextBlock block)=>block.IsVisible && block.HasAnimatedProperties && block.RenderTransform.HasAnimatedProperties;
                static bool Settled(TextBlock block)=>!block.HasAnimatedProperties && !block.RenderTransform.HasAnimatedProperties && !block.Foreground.HasAnimatedProperties;
                StyleLyricLines(11,12);
                bool started=new[]{11,12}.All(i=>Moving(lyricBlocks[i]) && Moving(translationBlocks[i]) && lyricBlocks[i].Foreground.HasAnimatedProperties);
                await Task.Delay(40);StyleLyricLines(12,13);await Task.Delay(500);
                bool released=new[]{11,12,13}.All(i=>Settled(lyricBlocks[i]) && Settled(translationBlocks[i]));
                checks["performance.completedLineClocksReleased"]=released;
                checks["performance.mainLyricsIndependentOfOverlayAnimations"]=started && released &&
                    lyricBlocks[13].RenderTransform is ScaleTransform {ScaleX:1} && translationBlocks[13].Opacity==.95;
                settings.ReduceMotion=true;
                StyleLyricLines(-1,-1);
                var untouchedRow=lyricBlocks[50].Foreground;
                settings.ReduceMotion=false;
                StyleLyricLines(-1,0,boundaryTransition:true);
                bool firstLineStarted=Moving(lyricBlocks[0]) && lyricBlocks[0].Foreground.HasAnimatedProperties &&
                    ReferenceEquals(untouchedRow,lyricBlocks[50].Foreground);
                await Task.Delay(400);
                checks["performance.firstLineBoundaryAnimatesAndSettles"]=firstLineStarted &&
                    Settled(lyricBlocks[0]) && Settled(translationBlocks[0]) &&
                    lyricBlocks[0].RenderTransform is ScaleTransform {ScaleX:1};
            }
            else checks["performance.animationCheckMode"]="System animations disabled; transition checks not exercised";
        }
        finally
        {
            settings.ReduceMotion=reduce;settings.OverlayAnimations=overlayAnimations;
            coordinator.SetTranslationVisibility(translations);SetArtwork(null);
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media.Animation;
using System.Windows.Data;
using System.Windows.Threading;
using LumaLyrics.Infrastructure;
namespace LumaLyrics.App;

public partial class OverlaySurface : UserControl
{
    bool reduceMotion;
    OverlayAppearance appearance=new();
    OverlayAppearance painted=new();
    FrameworkElement? previewScene;
    VisualBrush? previewBrush;
    Rect previewViewbox;
    (Rect View,Size Scene,double Dpi,OverlayAppearance Appearance,double? Light)? renderedLens;
    LiquidRefractionEngine? previewLens;
    bool previewLensUnavailable;
    ImageBrush? lensBrush;
    internal bool PreviewLensActive=>lensBrush is not null && ReferenceEquals(PreviewBackdrop.Background,lensBrush);
    double? previewBrightness;
    DispatcherOperation? pendingText;
    internal Action<double,double>? HeightTransitionRequested;
    public static readonly DependencyProperty CurrentTextProperty=DependencyProperty.Register(nameof(CurrentText),typeof(string),typeof(OverlaySurface),new PropertyMetadata("",TextChanged));
    public static readonly DependencyProperty NextTextProperty=DependencyProperty.Register(nameof(NextText),typeof(string),typeof(OverlaySurface),new PropertyMetadata("",TextChanged));
    public static readonly DependencyProperty CurrentTranslationProperty=DependencyProperty.Register(nameof(CurrentTranslation),typeof(string),typeof(OverlaySurface),new PropertyMetadata("",TextChanged));
    public static readonly DependencyProperty NextTranslationProperty=DependencyProperty.Register(nameof(NextTranslation),typeof(string),typeof(OverlaySurface),new PropertyMetadata("",TextChanged));
    public string CurrentText {get=>(string)GetValue(CurrentTextProperty);set=>SetValue(CurrentTextProperty,value);}
    public string NextText {get=>(string)GetValue(NextTextProperty);set=>SetValue(NextTextProperty,value);}
    public string CurrentTranslation {get=>(string)GetValue(CurrentTranslationProperty);set=>SetValue(CurrentTranslationProperty,value);}
    public string NextTranslation {get=>(string)GetValue(NextTranslationProperty);set=>SetValue(NextTranslationProperty,value);}
    public OverlaySurface()
    {
        InitializeComponent();SetBinding(CurrentTextProperty,new Binding("Current"));SetBinding(NextTextProperty,new Binding("Next"));
        SetBinding(CurrentTranslationProperty,new Binding("CurrentTranslation"));SetBinding(NextTranslationProperty,new Binding("NextTranslation"));
        Loaded+=(_,_)=>FlushText(false);Unloaded+=(_,_)=>{pendingText?.Abort();pendingText=null;StopTransitions();previewLens?.Dispose();previewLens=null;lensBrush=null;renderedLens=null;};
    }
    static void TextChanged(DependencyObject d,DependencyPropertyChangedEventArgs e)=>((OverlaySurface)d).QueueText();
    void QueueText()
    {
        // Current and Next arrive as separate bindings. Commit them together on the next render pass.
        if(pendingText?.Status==DispatcherOperationStatus.Pending)return;
        pendingText=Dispatcher.BeginInvoke(DispatcherPriority.Render,()=>{pendingText=null;FlushText(IsLoaded);});
    }
    void FlushText(bool animate)
    {
        pendingText?.Abort();pendingText=null;
        bool motion=animate && appearance.Animations && !reduceMotion && SystemParameters.ClientAreaAnimation;
        double previousHeight=ActualHeight;
        bool showCurrentChinese=!string.IsNullOrEmpty(CurrentTranslation) && !string.IsNullOrEmpty(CurrentText);
        bool showNextChinese=appearance.TwoLines && !string.IsNullOrEmpty(NextTranslation) && !string.IsNullOrEmpty(NextText);
        CurrentChinese.Visibility=CurrentChineseHost.Visibility=showCurrentChinese?Visibility.Visible:Visibility.Collapsed;
        NextChinese.Visibility=NextChineseHost.Visibility=showNextChinese?Visibility.Visible:Visibility.Collapsed;
        ReplaceLine(CurrentLine,OutgoingCurrent,CurrentText??"",1,motion);
        ReplaceLine(NextLine,OutgoingNext,NextText??"",appearance.NextOpacity,motion && appearance.TwoLines);
        ReplaceLine(CurrentChinese,OutgoingCurrentChinese,showCurrentChinese?CurrentTranslation??"":"",.83,motion);
        ReplaceLine(NextChinese,OutgoingNextChinese,showNextChinese?NextTranslation??"":"",appearance.NextOpacity*.85,motion && appearance.TwoLines);
        foreach(var line in new[]{CurrentLine,NextLine,OutgoingCurrent,OutgoingNext})
        {
            bool current=ReferenceEquals(line,CurrentLine);
            if(!current && line.Text.Length==0 && line.Inlines.Count==0)continue;
            string family=LyricFontRenderer.Apply(line,appearance,PreviewLanguage);
            if(current)renderedFont=family+", Global User Interface";
        }
        foreach(var line in new[]{CurrentChinese,NextChinese,OutgoingCurrentChinese,OutgoingNextChinese})
        {
            if(line.Text.Length==0 && line.Inlines.Count==0)continue;
            LyricFontRenderer.Apply(line,appearance,LyricFontRenderer.ChineseLanguage(line.Text,appearance.FontLanguage));
        }
        ApplyLineEffects();
        if(motion && HeightTransitionRequested is not null && IsLoaded && previousHeight>0 && ActualWidth>0)
        {
            double contentWidth=Math.Max(1,ActualWidth-Lines.Margin.Left-Lines.Margin.Right);
            double MeasureLine(TextBlock line){line.InvalidateMeasure();line.Measure(new Size(contentWidth,double.PositiveInfinity));double h=line.DesiredSize.Height;line.InvalidateMeasure();return h;}
            double targetHeight=Lines.Margin.Top+Lines.Margin.Bottom+MeasureLine(CurrentLine);
            if(CurrentChineseHost.Visibility==Visibility.Visible)targetHeight+=CurrentChineseHost.Margin.Top+CurrentChineseHost.Margin.Bottom+MeasureLine(CurrentChinese);
            if(NextHost.Visibility==Visibility.Visible)targetHeight+=NextHost.Margin.Top+NextHost.Margin.Bottom+MeasureLine(NextLine);
            if(NextChineseHost.Visibility==Visibility.Visible)targetHeight+=NextChineseHost.Margin.Top+NextChineseHost.Margin.Bottom+MeasureLine(NextChinese);
            if(double.IsFinite(targetHeight) && targetHeight>0 && Math.Abs(targetHeight-previousHeight)>=1.5)
                HeightTransitionRequested(previousHeight,targetHeight);
        }
    }
    protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi,newDpi);
        ApplyLineEffects();
    }
    void ApplyLineEffects()
    {
        var a=painted;
        var color=ColorOf(a.Color);
        double scale=VisualTreeHelper.GetDpi(this).DpiScaleX;
        Pair(CurrentLine,OutgoingCurrent,1);
        Pair(NextLine,OutgoingNext,a.NextOpacity);
        Pair(CurrentChinese,OutgoingCurrentChinese,.83);
        Pair(NextChinese,OutgoingNextChinese,a.NextOpacity*.85);

        void Pair(TextBlock incoming,TextBlock outgoing,double opacity)
        {
            ApplyLine(incoming,opacity);
            ApplyLine(outgoing,opacity);
        }
        void ApplyLine(TextBlock line,double opacity)
        {
            var p=OverlayContrast.ResolveTextProtection(a,line.FontSize,opacity,HasCjk(line.Text),color.R,color.G,color.B);
            if(p.UseOutline)
            {
                if(ContrastOutlineEffect.IsAvailable)
                {
                    if(line.Effect is not ContrastOutlineEffect effect || !effect.Matches(p,scale))
                        line.Effect=new ContrastOutlineEffect(p,scale);
                }
                else line.Effect=new DropShadowEffect{Color=p.UseLightOutline?Colors.White:Colors.Black,
                    ShadowDepth=0,BlurRadius=p.OutlineRadiusDip*2,Opacity=p.OutlineOpacity};
            }
            else line.Effect=a.Shadow?new DropShadowEffect{Color=Colors.Black,ShadowDepth=1.5,BlurRadius=6,Opacity=a.ShadowStrength}:null;
        }
    }
    static bool HasCjk(string text)
    {
        foreach(var rune in text.EnumerateRunes())
            if(rune.Value is >=0x3040 and <=0x318f or >=0x31a0 and <=0x31bf or >=0x31f0 and <=0x31ff
                or >=0xff66 and <=0xffdc or >=0x1aff0 and <=0x1b16f or >=0x1100 and <=0x11ff
                or >=0xa960 and <=0xa97f or >=0xac00 and <=0xd7ff or >=0x3400 and <=0x4dbf
                or >=0x4e00 and <=0x9fff or >=0xf900 and <=0xfaff or >=0x20000 and <=0x3347f)return true;
        return false;
    }
    void ReplaceLine(TextBlock incoming,TextBlock outgoing,string text,double opacity,bool animate)
    {
        if(incoming.Text==text)return;
        string previous=incoming.Text;double oldOpacity=incoming.Opacity;
        StopLine(incoming,outgoing,opacity);incoming.Text=text;
        if(!animate || previous.Length==0 || text.Length==0)return;
        outgoing.Text=previous;outgoing.Opacity=oldOpacity;
        var enter=new TranslateTransform(0,7);var exit=new TranslateTransform();incoming.RenderTransform=enter;outgoing.RenderTransform=exit;
        var duration=TimeSpan.FromMilliseconds(appearance.TransitionMs);var easing=new CubicEase{EasingMode=EasingMode.EaseOut};
        var fade=new DoubleAnimation(0,opacity,duration){EasingFunction=easing,FillBehavior=FillBehavior.Stop};
        object generation=new();incoming.Tag=generation;
        fade.Completed+=(_,_)=>{if(ReferenceEquals(incoming.Tag,generation))StopLine(incoming,outgoing,opacity);};
        incoming.BeginAnimation(OpacityProperty,fade,HandoffBehavior.SnapshotAndReplace);
        enter.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(7,0,duration){EasingFunction=easing,FillBehavior=FillBehavior.Stop});
        // Return the base transform to its final position once the animation clock finishes.
        enter.Y=0;
        var exitDuration=TimeSpan.FromMilliseconds(appearance.TransitionMs*.7);
        outgoing.BeginAnimation(OpacityProperty,new DoubleAnimation(oldOpacity,0,exitDuration){EasingFunction=easing,FillBehavior=FillBehavior.HoldEnd});
        exit.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(0,-5,exitDuration){EasingFunction=easing});
    }
    static void StopLine(TextBlock incoming,TextBlock outgoing,double opacity)
    {
        if(incoming.RenderTransform is TranslateTransform enter)enter.BeginAnimation(TranslateTransform.YProperty,null);
        if(outgoing.RenderTransform is TranslateTransform exit)exit.BeginAnimation(TranslateTransform.YProperty,null);
        incoming.Tag=null;incoming.BeginAnimation(OpacityProperty,null);incoming.Opacity=opacity;incoming.RenderTransform=Transform.Identity;
        outgoing.BeginAnimation(OpacityProperty,null);outgoing.Opacity=0;outgoing.Text="";outgoing.RenderTransform=Transform.Identity;
    }
    void StopTransitions()
    {
        StopLine(CurrentLine,OutgoingCurrent,1);
        StopLine(NextLine,OutgoingNext,appearance.NextOpacity);
        StopLine(CurrentChinese,OutgoingCurrentChinese,.83);
        StopLine(NextChinese,OutgoingNextChinese,appearance.NextOpacity*.85);
    }
    internal (double Opacity,double OutgoingOpacity,string Text,string OutgoingText) TransitionState=>(CurrentLine.Opacity,OutgoingCurrent.Opacity,CurrentLine.Text,OutgoingCurrent.Text);
    internal double CurrentCenterY=>CurrentHost.TranslatePoint(new Point(0,CurrentHost.ActualHeight/2),this).Y;
    internal double CurrentHeight=>CurrentHost.ActualHeight;
    internal static Color ColorOf(string value) => (Color)ColorConverter.ConvertFromString(value);
    static SolidColorBrush Solid(string value,double opacity=1) {var b=new SolidColorBrush(ColorOf(value)){Opacity=opacity};b.Freeze();return b;}
    public void Apply(OverlayAppearance options,bool reduceMotion=false)
    {
        var a=options.Normalize();appearance=a;this.reduceMotion=reduceMotion;StopTransitions();
        if(previewBrightness.HasValue)a=OverlayContrast.Paint(a,OverlayContrast.UseDarkText(previewBrightness.Value,false));
        painted=a;
        Material.Apply(a,reduceMotion);
        UpdatePreviewBackdrop();
        Lines.Margin=new(a.Padding,Math.Max(12,a.Padding*.65),a.Padding,Math.Max(12,a.Padding*.65));
        var weight=a.Weight switch{"Normal"=>FontWeights.Normal,"Medium"=>FontWeights.Medium,"Bold"=>FontWeights.Bold,_=>FontWeights.SemiBold};
        foreach(var line in new[]{CurrentLine,NextLine,OutgoingCurrent,OutgoingNext,CurrentChinese,NextChinese,OutgoingCurrentChinese,OutgoingNextChinese})
        {
            line.Foreground=Solid(a.Color);line.FontWeight=weight;
            line.TextAlignment=Enum.Parse<TextAlignment>(a.Alignment);
        }
        CurrentLine.FontSize=OutgoingCurrent.FontSize=a.FontSize;CurrentLine.LineHeight=OutgoingCurrent.LineHeight=a.FontSize*1.4;
        NextLine.FontSize=OutgoingNext.FontSize=a.FontSize*a.NextScale;NextLine.LineHeight=OutgoingNext.LineHeight=NextLine.FontSize*1.45;
        NextLine.Opacity=a.NextOpacity;NextLine.FontWeight=OutgoingNext.FontWeight=FontWeights.Normal;NextHost.Margin=new(0,a.LineGap,0,0);
        CurrentChinese.FontSize=OutgoingCurrentChinese.FontSize=Math.Max(12,a.FontSize*.56);
        CurrentChinese.LineHeight=OutgoingCurrentChinese.LineHeight=CurrentChinese.FontSize*1.5;
        CurrentChinese.FontWeight=OutgoingCurrentChinese.FontWeight=FontWeights.Normal;
        NextChinese.FontSize=OutgoingNextChinese.FontSize=Math.Max(11,a.FontSize*a.NextScale*.68);
        NextChinese.LineHeight=OutgoingNextChinese.LineHeight=NextChinese.FontSize*1.5;
        NextChinese.FontWeight=OutgoingNextChinese.FontWeight=FontWeights.Normal;
        NextHost.Visibility=a.TwoLines?Visibility.Visible:Visibility.Collapsed;
        FlushText(false);UpdateClip();
    }
    internal string? PreviewLanguage {get;set;}
    string renderedFont="";
    internal string RenderedFont=>renderedFont;
    internal void SetPreviewBrightness(double value){previewBrightness=value;Apply(appearance,reduceMotion);}
    internal void SetInteraction(Point point,bool active)=>Material.SetInteraction(point,active);
    internal void AttachPreviewBackdrop(FrameworkElement scene)
    {
        previewScene=scene;previewBrush=new VisualBrush(scene){ViewboxUnits=BrushMappingMode.Absolute,Stretch=Stretch.Fill};
        PreviewBackdrop.Background=previewBrush;LayoutUpdated+=(_,_)=>UpdatePreviewBackdrop();
        UpdatePreviewBackdrop();
    }
    void UpdatePreviewBackdrop()
    {
        bool visible=previewScene is not null && !appearance.Transparent && appearance.Opacity>0 && appearance.SystemBlur && appearance.Material is "liquid" or "frost";
        PreviewBackdrop.Visibility=visible?Visibility.Visible:Visibility.Hidden;
        if(!visible)
        {
            PreviewBackdrop.Effect=null;
            if(previewScene is not null){PreviewBackdrop.Background=previewBrush;Material.SetDockFinish(false);}
            return;
        }
        bool frost=appearance.Material=="frost";
        if(IsLoaded && ActualWidth>0 && ActualHeight>0){
            var origin=TranslatePoint(new Point(),previewScene!);
            var rect=new Rect(origin.X,origin.Y,ActualWidth,ActualHeight);
            if(rect!=previewViewbox){previewViewbox=rect;previewBrush!.Viewbox=rect;}
            if(!frost && appearance.LiquidRefraction && !SystemParameters.HighContrast && DrawPreviewLens(rect)){
                PreviewBackdrop.Background=lensBrush;PreviewBackdrop.Effect=null;
                PreviewBackdrop.Opacity=appearance.BackgroundEffectOpacity();Material.SetDockFinish(true);
                return;
            }
        }
        Material.SetDockFinish(false);
        PreviewBackdrop.Background=previewBrush;
        PreviewBackdrop.Opacity=(frost?.98:.78)*appearance.BackgroundEffectOpacity();
        double radius=frost?22+12*appearance.GlassIntensity:7+7*appearance.GlassIntensity;
        if(PreviewBackdrop.Effect is not BlurEffect blur || blur.Radius!=radius)
            PreviewBackdrop.Effect=new BlurEffect{Radius=radius,RenderingBias=RenderingBias.Quality};
    }
    // Only the editor's original, synthetic wallpaper is sampled here. Never read the
    // desktop into managed memory. Cache the preview; text changes are not repaint ticks.
    bool DrawPreviewLens(Rect view)
    {
        if(previewLensUnavailable || previewScene is null)return false;
        double dpi=VisualTreeHelper.GetDpi(this).DpiScaleX;
        var key=(view,previewScene.RenderSize,dpi,appearance,previewBrightness);
        if(renderedLens==key && lensBrush is not null)return true;
        int w=(int)Math.Ceiling(view.Width*dpi),h=(int)Math.Ceiling(view.Height*dpi);
        if(w<=0 || h<=0 || (long)w*h>4000000)return false;
        try{
            const int margin=32;
            int sw=w+2*margin,sh=h+2*margin;
            var scene=new DrawingVisual();
            using(var dc=scene.RenderOpen()){
                var backdrop=new VisualBrush(previewScene){ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect(view.X-margin/dpi,view.Y-margin/dpi,sw/dpi,sh/dpi),Stretch=Stretch.Fill};
                dc.DrawRectangle(backdrop,null,new Rect(0,0,sw/dpi,sh/dpi));
            }
            var frame=new RenderTargetBitmap(sw,sh,96*dpi,96*dpi,PixelFormats.Pbgra32);
            frame.Render(scene);var bg=new byte[sw*sh*4];frame.CopyPixels(bg,sw*4,0);
            previewLens??=new();
            var pixels=previewLens.RenderOffscreenBgra(bg,sw,sh,w,h,margin,margin,
                (float)(appearance.ResolveCornerRadius(view.Width,view.Height)*dpi),(float)dpi,1,appearance,out _);
            var bitmap=BitmapSource.Create(w,h,96*dpi,96*dpi,PixelFormats.Pbgra32,null,pixels,w*4);bitmap.Freeze();
            lensBrush=new ImageBrush(bitmap){Stretch=Stretch.Fill};lensBrush.Freeze();renderedLens=key;
            return true;
        }
        catch(Exception ex) when(ex is ExternalException or InvalidOperationException or NotSupportedException){
            previewLensUnavailable=true;previewLens?.Dispose();previewLens=null;return false;
        }
    }
    void SurfaceSizeChanged(object sender,SizeChangedEventArgs e){UpdateClip();UpdatePreviewBackdrop();}
    void UpdateClip()
    {
        if(Surface.ActualWidth<=0 || Surface.ActualHeight<=0)return;
        var bounds=new Rect(Surface.RenderSize);
        double radius=appearance.ResolveCornerRadius(bounds.Width,bounds.Height);
        var shape=new RectangleGeometry(bounds,radius,radius);
        // A retiring line can still extend beyond the current panel while it fades.
        // Anchor the mask to the panel instead of stretching it over the visual's ink bounds.
        var mask=new DrawingBrush(new GeometryDrawing(Brushes.White,null,shape))
        {
            ViewboxUnits=BrushMappingMode.Absolute,Viewbox=bounds,
            ViewportUnits=BrushMappingMode.Absolute,Viewport=bounds
        };
        mask.Freeze();
        Surface.OpacityMask=mask;
    }
}

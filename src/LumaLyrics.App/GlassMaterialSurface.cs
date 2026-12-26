using System.Windows;
using System.Windows.Media;
using LumaLyrics.Infrastructure;
namespace LumaLyrics.App;

// Foreground optics only: the compositor (or the local preview scene) supplies the
// real backdrop. Keep the central reading area quiet and let the curved edge carry light.
internal sealed class GlassMaterialSurface : FrameworkElement
{
    OverlayAppearance appearance=new();
    Point light=new(.25,0);
    bool active,reduceMotion;
    static readonly Brush grain=CreateGrain();
    Brush? background,highlight;
    Pen? meniscus,rim,innerRim;

    public GlassMaterialSurface()=>BuildOptics();

    internal void Apply(OverlayAppearance value,bool reduced)
    {
        var old=appearance;
        if(old==value && reduceMotion==reduced)return;
        appearance=value;
        reduceMotion=reduced;
        if((old.Material,old.Transparent,old.Opacity,old.Background,old.Accent,old.GlassIntensity,old.Border)!=
           (value.Material,value.Transparent,value.Opacity,value.Background,value.Accent,value.GlassIntensity,value.Border))
            BuildOptics();
        InvalidateVisual();
    }
    void BuildOptics()
    {
        var a=appearance;
        background=highlight=null;
        meniscus=rim=innerRim=null;
        if(a.Transparent || a.Opacity<=0)return;
        background=Solid(a.Background,a.Opacity);
        switch(a.Material)
        {
            case "liquid":
                double strength=.32+.68*a.GlassIntensity;
                highlight=Vertical(("#99FFFFFF",0),("#26FFFFFF",.025),("#00FFFFFF",.16),
                    ("#00060E1D",.81),("#18060E1D",1));
                meniscus=Frozen(new Pen(Vertical(("#00030B1B",.58),("#12030B1B",.85),("#50030B1B",1)),4));
                if(a.Border)
                {
                    // 315° to 135°: strongest reflection at the upper left, a second glint opposite.
                    rim=Frozen(new Pen(Gradient(strength,("#FFFFFFFF",0),("#BCFFFFFF",.14),
                        ("#20FFFFFF",.42),("#42031022",.62),("#88FFFFFF",.86),("#F4FFFFFF",1)),1.25));
                    innerRim=Frozen(new Pen(Vertical(("#94FFFFFF",0),("#28FFFFFF",.21),
                        ("#0AFFFFFF",.56),("#52FFFFFF",1)),1));
                }
                break;

                LinearGradientBrush Vertical(params (string Color,double Position)[] stops)
                {
                    var brush=new LinearGradientBrush{StartPoint=new(.5,0),EndPoint=new(.5,1),Opacity=strength};
                    foreach(var stop in stops)brush.GradientStops.Add(new(OverlaySurface.ColorOf(stop.Color),stop.Position));
                    return Frozen(brush);
                }
            case "frost":
                highlight=Gradient(1,("#20FFFFFF",0),("#04FFFFFF",.55),("#0BFFFFFF",1));
                if(a.Border)rim=Frozen(new Pen(Gradient(1,("#9CFFFFFF",0),("#18FFFFFF",.5),("#20A6AEB8",1)),1));
                break;
            default:
                if(a.Material=="aurora")
                    highlight=Gradient(a.GlassIntensity*.43,(a.Accent,0),("#778CE1",.42),("#469AAB",1));
                else if(a.Material is "material" or "paper")
                    highlight=Frozen(new RadialGradientBrush(OverlaySurface.ColorOf(a.Accent),Colors.Transparent)
                    {
                        Center=new(.98,1),GradientOrigin=new(.98,1),RadiusX=.8,RadiusY=1.5,Opacity=a.GlassIntensity*.16
                    });
                if(a.Border)rim=Frozen(new Pen(Solid("#FFFFFF",.16),1));
                break;
        }
    }
    internal void SetInteraction(Point point,bool value)
    {
        var next=reduceMotion || !appearance.Animations?new Point(.25,0):new Point(Math.Clamp(point.X,0,1),Math.Clamp(point.Y,0,1));
        if(active==value && (next-light).Length<.008)return;
        light=next;active=value;
        if(appearance.Material=="liquid")InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        var a=appearance;if(background is null || ActualWidth<=0 || ActualHeight<=0)return;
        var bounds=new Rect(0,0,ActualWidth,ActualHeight);double radius=a.ResolveCornerRadius(bounds.Width,bounds.Height);
        var shape=new RectangleGeometry(bounds,radius,radius);dc.PushClip(shape);
        dc.DrawRoundedRectangle(background,null,bounds,radius,radius);
        // Every optical layer must also disappear continuously as the background reaches zero.
        dc.PushOpacity(a.BackgroundEffectOpacity());
        if(a.Material=="liquid")
        {
            // Wide, soft reflection and a neutral meniscus rather than a colored neon glow.
            var reflection=new RadialGradientBrush(Colors.White,Colors.Transparent){Center=new(light.X,-.04),GradientOrigin=new(light.X,-.04),RadiusX=.7,RadiusY=.42,Opacity=(.14+(active?.08:0))*a.GlassIntensity};
            dc.DrawRectangle(reflection,null,bounds);
        }
        if(highlight is not null)dc.DrawRectangle(highlight,null,bounds);
        if(a.Material=="frost")
        {
            dc.PushOpacity(.22+.22*a.GlassIntensity);dc.DrawRectangle(grain,null,bounds);dc.Pop();
        }
        DrawEdge(meniscus,1.5);
        DrawEdge(rim,.5);
        DrawEdge(innerRim,1.7);
        dc.Pop();dc.Pop();

        void DrawEdge(Pen? pen,double inset)
        {
            if(pen is null)return;
            double insetRadius=Math.Max(0,radius-inset);
            dc.DrawRoundedRectangle(null,pen,Inset(bounds,inset),insetRadius,insetRadius);
        }
    }
    static Rect Inset(Rect r,double value)=>new(value,value,Math.Max(0,r.Width-value*2),Math.Max(0,r.Height-value*2));
    static T Frozen<T>(T resource) where T:Freezable
    {
        resource.Freeze();
        return resource;
    }
    static SolidColorBrush Solid(string value,double opacity)=>Frozen(new SolidColorBrush(OverlaySurface.ColorOf(value)){Opacity=opacity});
    static LinearGradientBrush Gradient(double opacity,params (string Color,double Position)[] stops)
    {
        var brush=new LinearGradientBrush{StartPoint=new(0,0),EndPoint=new(1,1),Opacity=opacity};
        foreach(var stop in stops)brush.GradientStops.Add(new(OverlaySurface.ColorOf(stop.Color),stop.Position));
        return Frozen(brush);
    }
    static Brush CreateGrain()
    {
        var drawing=new DrawingGroup();using(var dc=drawing.Open())
            for(int i=0;i<38;i++){int x=(i*29+7)%64,y=(i*43+11)%64;dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(15,255,255,255)),null,new Rect(x,y,1,1));dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(7,0,0,0)),null,new Rect((x+13)%64,(y+19)%64,1,1));}
        var brush=new DrawingBrush(drawing){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,64,64),ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,64,64)};brush.Freeze();return brush;
    }
}

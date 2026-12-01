using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace LumaLyrics.App;

public sealed class VectorIconConverter : IValueConverter
{
    static readonly IReadOnlyDictionary<string,Geometry> icons=new Dictionary<string,Geometry>
    {
        ["\uE921"]=Create("M5,12 H19"),
        ["\uE922"]=Create("M5.5,5.5 H18.5 V18.5 H5.5 Z"),
        ["\uE8BB"]=Create("M6,6 L18,18 M18,6 L6,18"),
        ["\uE892"]=Create("M6,5.5 V18.5 M18,6 L9.5,12 L18,18 Z"),
        ["\uE893"]=Create("M18,5.5 V18.5 M6,6 L14.5,12 L6,18 Z"),
        ["\uE768"]=Create("M7.5,5 L19,12 L7.5,19 Z"),
        ["\uE769"]=Create("M7.5,5.5 H10.5 V18.5 H7.5 Z M13.5,5.5 H16.5 V18.5 H13.5 Z"),
        ["\uE72C"]=Create("M19,12 A7,7 0 1 1 16.9,7.1 M19,4.5 V8.5 H15"),
        ["\uE8F1"]=Create("M4,6.5 H20 M4,12 H20 M4,17.5 H14"),
        ["\uE70D"]=Create("M6,9 L12,15 L18,9")
    };

    static Geometry Create(string data)
    {
        var geometry=Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
        value is string glyph && icons.TryGetValue(glyph,out var geometry)?geometry:Geometry.Empty;

    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>
        Binding.DoNothing;
}

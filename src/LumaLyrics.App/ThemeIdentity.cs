using System.Windows;

namespace LumaLyrics.App;

public static class ThemeIdentity
{
    public static readonly DependencyProperty LabelProperty=DependencyProperty.RegisterAttached("Label",typeof(string),typeof(ThemeIdentity),new PropertyMetadata(""));
    public static string GetLabel(DependencyObject element)=>(string)element.GetValue(LabelProperty);
    public static void SetLabel(DependencyObject element,string value)=>element.SetValue(LabelProperty,value);

    public static readonly DependencyProperty SuppressChromeProperty=DependencyProperty.RegisterAttached("SuppressChrome",typeof(bool),typeof(ThemeIdentity),new PropertyMetadata(false));
    public static bool GetSuppressChrome(DependencyObject element)=>(bool)element.GetValue(SuppressChromeProperty);
    public static void SetSuppressChrome(DependencyObject element,bool value)=>element.SetValue(SuppressChromeProperty,value);
}

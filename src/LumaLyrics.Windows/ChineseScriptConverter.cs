namespace LumaLyrics.Windows;

public static class ChineseScriptConverter
{
    public static string Convert(string text, string mode)
        => LumaLyrics.Core.ChineseScript.Convert(text, mode);
}

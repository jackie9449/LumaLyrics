namespace LumaLyrics.Infrastructure;

public sealed record OverlayFontSpec(string Id, string Name, IReadOnlyList<string> Languages, IReadOnlyList<string> Scripts,
    int? FixedWeight = null, string? AssetPath = null);

public sealed record DownloadableFontSpec(string Id, string Name, string StyleTag, IReadOnlyList<string> Languages,
    string FileName, string RepoPath, long ApproxBytes, string Repo = "google/fonts@main");

public static class AndroidOverlayFontCatalog
{
    private static readonly IReadOnlyList<string> WesternScripts = Array.AsReadOnly(new[] { "Latn", "Cyrl", "Grek" });
    private static readonly IReadOnlyList<string> LatinScript = Array.AsReadOnly(new[] { "Latn" });
    private static readonly StringComparer IdComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> DisplayAndMonoFonts = new(IdComparer)
        { "casual", "cursive", "Carrois Gothic SC", "serif-monospace", "monospace", "Caveat" };

    public static IReadOnlyList<OverlayFontSpec> BuiltIn { get; } = Array.AsReadOnly<OverlayFontSpec>(
    [
        new("", "系统默认", [], []),
        .. Cjk("zh-Hans", "SC", "简体中文", "简体"),
        .. Cjk("zh-Hant", "TC", "繁体中文", "繁体"),
        .. Cjk("ja", "JP", "日文", "日文"),
        .. Cjk("ko", "KR", "韩文", "韩文"),
        new("sans-serif", "无衬线标准", [], WesternScripts),
        new("sans-serif-thin", "无衬线极细", [], WesternScripts, FixedWeight: 100),
        new("sans-serif-light", "无衬线纤细", [], WesternScripts, FixedWeight: 300),
        new("sans-serif-medium", "无衬线中等", [], WesternScripts, FixedWeight: 500),
        new("sans-serif-black", "无衬线粗黑", [], WesternScripts, FixedWeight: 900),
        new("sans-serif-condensed", "窄体无衬线", [], WesternScripts),
        new("sans-serif-condensed-light", "窄体纤细", [], WesternScripts, FixedWeight: 300),
        new("serif", "衬线体", [], WesternScripts),
        new("Noto Sans", "Noto Sans · 多语无衬线", [], WesternScripts, AssetPath: "Fonts/NotoSans-Regular.ttf"),
        new("Noto Serif", "Noto Serif · 多语衬线", [], WesternScripts),
        new("Source Sans Pro", "Source Sans Pro", [], WesternScripts),
        new("monospace", "等宽体", [], LatinScript),
        new("serif-monospace", "衬线等宽", [], LatinScript),
        new("casual", "手写随性", [], LatinScript),
        new("cursive", "英文花体", [], LatinScript),
        new("Carrois Gothic SC", "Carrois Gothic SC · 小型大写", [], LatinScript),
        new("Oswald", "Oswald · 窄体标题", [], ["Latn", "Cyrl"], AssetPath: "Fonts/Oswald-VF.ttf"),
        new("JetBrains Mono", "JetBrains Mono · 现代等宽", [], WesternScripts, AssetPath: "Fonts/JetBrainsMono-VF.ttf"),
        new("Comfortaa", "Comfortaa · 圆润几何", [], WesternScripts, AssetPath: "Fonts/Comfortaa-VF.ttf"),
        new("Lora", "Lora · 优雅衬线", [], ["Latn", "Cyrl"], AssetPath: "Fonts/Lora-VF.ttf"),
        new("Playfair Display", "Playfair Display · 古典衬线", [], ["Latn", "Cyrl"], AssetPath: "Fonts/PlayfairDisplay-VF.ttf"),
        new("Caveat", "Caveat · 手写体", [], ["Latn", "Cyrl"], AssetPath: "Fonts/Caveat-VF.ttf"),
        Western("Barlow", "Barlow-Regular.ttf", ["Latn"]),
        Western("Cabin", "Cabin-VF.ttf", ["Latn"]),
        Western("DM Sans", "DMSans-VF.ttf", [], ["vi"]),
        Western("Exo 2", "Exo2-VF.ttf", ["Latn", "Cyrl"]),
        Western("Golos Text", "GolosText-VF.ttf", ["Cyrl"], ["vi"]),
        Western("Josefin Sans", "JosefinSans-VF.ttf", ["Latn"]),
        Western("Karla", "Karla-VF.ttf", [], ["vi"]),
        Western("Lexend", "Lexend-VF.ttf", ["Latn"]),
        Western("Manrope", "Manrope-VF.ttf", ["Latn", "Cyrl", "Grek"]),
        Western("Mulish", "Mulish-VF.ttf", ["Latn", "Cyrl"]),
        Western("Nunito", "Nunito-VF.ttf", ["Latn", "Cyrl"]),
        Western("Outfit", "Outfit-VF.ttf", [], ["vi"]),
        Western("Plus Jakarta Sans", "PlusJakartaSans-VF.ttf", ["Latn"]),
        Western("Poppins", "Poppins-Regular.ttf", [], ["vi"]),
        Western("Quicksand", "Quicksand-VF.ttf", ["Latn"]),
        Western("Raleway", "Raleway-VF.ttf", ["Latn", "Cyrl"]),
        Western("Space Grotesk", "SpaceGrotesk-VF.ttf", ["Latn"]),
        Western("Syne", "Syne-VF.ttf", ["Grek"], ["vi"]),
        Western("Titillium Web", "TitilliumWeb-Regular.ttf", [], ["vi"]),
        Western("Varela Round", "VarelaRound-Regular.ttf", ["Latn"]),
        Western("Abril Fatface", "AbrilFatface-Regular.ttf", [], ["vi"]),
        Western("Alfa Slab One", "AlfaSlabOne-Regular.ttf", ["Latn"]),
        Western("Anton", "Anton-Regular.ttf", ["Latn"]),
        Western("Archivo Black", "ArchivoBlack-Regular.ttf", [], ["vi"]),
        Western("Bebas Neue", "BebasNeue-Regular.ttf", [], ["vi"]),
        Western("Black Ops One", "BlackOpsOne-Regular.ttf", ["Latn"]),
        Western("Cinzel Decorative", "CinzelDecorative-Regular.ttf", [], ["vi"]),
        Western("Righteous", "Righteous-Regular.ttf", [], ["vi"]),
        Western("Ruslan Display", "RuslanDisplay-Regular.ttf", ["Cyrl"], ["vi"]),
        Western("Russo One", "RussoOne-Regular.ttf", ["Cyrl"], ["vi"]),
        Western("Stalinist One", "StalinistOne-Regular.ttf", ["Cyrl"], ["pl", "cs", "tr", "vi"]),
        Western("Tektur", "Tektur-VF.ttf", ["Latn", "Cyrl", "Grek"]),
        Western("Arvo", "Arvo-Regular.ttf", [], ["fr", "pl", "cs", "tr", "vi"]),
        Western("Bitter", "Bitter-VF.ttf", ["Latn", "Cyrl"]),
        Western("Bodoni Moda", "BodoniModa-VF.ttf", [], ["vi"]),
        Western("Brygada 1918", "Brygada1918-VF.ttf", ["Latn", "Cyrl", "Grek"]),
        Western("Cinzel", "Cinzel-VF.ttf", [], ["vi"]),
        Western("Crimson Pro", "CrimsonPro-VF.ttf", ["Latn"]),
        Western("Libre Baskerville", "LibreBaskerville-VF.ttf", [], ["vi"]),
        Western("Prata", "Prata-Regular.ttf", ["Cyrl"], ["fr", "pl", "cs", "tr"]),
        Western("Spectral", "Spectral-Regular.ttf", ["Latn", "Cyrl"]),
        Western("Anonymous Pro", "AnonymousPro-Regular.ttf", ["Cyrl", "Grek"], ["vi"]),
        Western("Cousine", "Cousine-Regular.ttf", ["Latn", "Cyrl", "Grek"]),
        Western("Fira Code", "FiraCode-VF.ttf", ["Cyrl", "Grek"], ["vi"]),
        Western("IBM Plex Mono", "IBMPlexMono-Regular.ttf", ["Latn", "Cyrl"]),
        Western("Orbitron", "Orbitron-VF.ttf", [], ["da", "no", "pl", "cs", "tr", "vi"]),
        Western("Press Start 2P", "PressStart2P-Regular.ttf", ["Cyrl", "Grek"], ["vi"]),
        Western("Roboto Mono", "RobotoMono-VF.ttf", ["Latn", "Cyrl", "Grek"]),
        Western("Source Code Pro", "SourceCodePro-VF.ttf", ["Latn", "Cyrl", "Grek"]),
        Western("Space Mono", "SpaceMono-Regular.ttf", ["Latn"]),
        Western("Amatic SC", "AmaticSC-Regular.ttf", ["Latn", "Cyrl"]),
        Western("Bad Script", "BadScript-Regular.ttf", ["Latn", "Cyrl"]),
        Western("Dancing Script", "DancingScript-VF.ttf", ["Latn"]),
        Western("Marck Script", "MarckScript-Regular.ttf", ["Cyrl"], ["vi"]),
        Western("Pacifico", "Pacifico-Regular.ttf", ["Latn", "Cyrl"]),
        new("Noto Sans Arabic", "Noto Sans Arabic · 现代无衬线", ["ar"], [], AssetPath: "Fonts/NotoSansArabic-Regular.ttf"),
        new("Noto Naskh Arabic", "Noto Naskh Arabic · 传统纳斯赫", ["ar"], []),
        new("Noto Naskh Arabic UI", "Noto Naskh Arabic UI · 紧凑体", ["ar"], []),
        new("Noto Naskh Arabic Bold", "Noto Naskh Arabic · 粗体", ["ar"], [], FixedWeight: 700),
        new("Tajawal", "Tajawal", ["ar"], [], AssetPath: "Fonts/Tajawal-Regular.ttf"),
        new("Reem Kufi", "Reem Kufi", ["ar"], [], AssetPath: "Fonts/ReemKufi-VF.ttf"),
        new("Marhey", "Marhey", ["ar"], [], AssetPath: "Fonts/Marhey-VF.ttf"),
        new("Lateef", "Lateef", ["ar"], [], AssetPath: "Fonts/Lateef-Regular.ttf"),
        new("Readex Pro", "Readex Pro", ["ar"], [], AssetPath: "Fonts/ReadexPro-VF.ttf"),
        new("Amiri", "Amiri", ["ar"], [], AssetPath: "Fonts/Amiri-Regular.ttf"),
        new("Noto Sans Hebrew", "Noto Sans Hebrew · 无衬线", ["he"], [], AssetPath: "Fonts/NotoSansHebrew-Regular.ttf"),
        new("Noto Sans Hebrew Bold", "Noto Sans Hebrew · 粗体", ["he"], [], FixedWeight: 700),
        new("Noto Serif Hebrew", "Noto Serif Hebrew · 衬线体", ["he"], []),
        new("Noto Serif Hebrew Bold", "Noto Serif Hebrew · 粗衬线", ["he"], [], FixedWeight: 700),
        new("Suez One", "Suez One", ["he"], [], AssetPath: "Fonts/SuezOne-Regular.ttf"),
        new("Secular One", "Secular One", ["he"], [], AssetPath: "Fonts/SecularOne-Regular.ttf"),
        new("Assistant", "Assistant", ["he"], [], AssetPath: "Fonts/Assistant-VF.ttf"),
        new("Heebo", "Heebo", ["he"], [], AssetPath: "Fonts/Heebo-VF.ttf"),
        new("David Libre", "David Libre", ["he"], [], AssetPath: "Fonts/DavidLibre-Regular.ttf"),
        new("Frank Ruhl Libre", "Frank Ruhl Libre", ["he"], [], AssetPath: "Fonts/FrankRuhlLibre-VF.ttf"),
        new("Noto Sans Devanagari", "Noto Sans Devanagari · 无衬线", ["hi"], [], AssetPath: "Fonts/NotoSansDevanagari-Regular.ttf"),
        new("Noto Sans Devanagari Light", "Noto Sans Devanagari · 纤细", ["hi"], [], FixedWeight: 300),
        new("Noto Sans Devanagari UI", "Noto Sans Devanagari UI · 紧凑体", ["hi"], []),
        new("Noto Serif Devanagari", "Noto Serif Devanagari · 衬线体", ["hi"], []),
        new("Yatra One", "Yatra One", ["hi"], [], AssetPath: "Fonts/YatraOne-Regular.ttf"),
        new("Teko", "Teko", ["hi"], [], AssetPath: "Fonts/Teko-VF.ttf"),
        new("Hind", "Hind", ["hi"], [], AssetPath: "Fonts/Hind-Regular.ttf"),
        new("Rozha One", "Rozha One", ["hi"], [], AssetPath: "Fonts/RozhaOne-Regular.ttf"),
        new("Karma", "Karma", ["hi"], [], AssetPath: "Fonts/Karma-Regular.ttf"),
        new("Kalam", "Kalam", ["hi"], [], AssetPath: "Fonts/Kalam-Regular.ttf"),
        new("Noto Sans Thai", "Noto Sans Thai · 无衬线", ["th"], [], AssetPath: "Fonts/NotoSansThai-Regular.ttf"),
        new("Noto Sans Thai UI", "Noto Sans Thai UI · 紧凑体", ["th"], []),
        new("Noto Sans Thai Bold", "Noto Sans Thai · 粗体", ["th"], [], FixedWeight: 700),
        new("Noto Serif Thai", "Noto Serif Thai · 衬线体", ["th"], []),
        new("Chakra Petch", "Chakra Petch", ["th"], [], AssetPath: "Fonts/ChakraPetch-Regular.ttf"),
        new("Sarabun", "Sarabun", ["th"], [], AssetPath: "Fonts/Sarabun-Regular.ttf"),
        new("Mali", "Mali", ["th"], [], AssetPath: "Fonts/Mali-Regular.ttf"),
        new("Charm", "Charm", ["th"], [], AssetPath: "Fonts/Charm-Regular.ttf"),
        new("Prompt", "Prompt", ["th"], [], AssetPath: "Fonts/Prompt-Regular.ttf"),
        new("Kanit", "Kanit", ["th"], [], AssetPath: "Fonts/Kanit-Regular.ttf"),
        new("Noto Sans Bengali", "Noto Sans Bengali · 无衬线", ["bn"], [], AssetPath: "Fonts/NotoSansBengali-Regular.ttf"),
        new("Noto Sans Bengali Light", "Noto Sans Bengali · 纤细", ["bn"], [], FixedWeight: 300),
        new("Noto Sans Bengali UI", "Noto Sans Bengali UI · 紧凑体", ["bn"], []),
        new("Noto Serif Bengali", "Noto Serif Bengali · 衬线体", ["bn"], []),
        new("Mina", "Mina", ["bn"], [], AssetPath: "Fonts/Mina-Regular.ttf"),
        new("Galada", "Galada", ["bn"], [], AssetPath: "Fonts/Galada-Regular.ttf"),
        new("Atma", "Atma", ["bn"], [], AssetPath: "Fonts/Atma-Regular.ttf"),
        new("Hind Siliguri", "Hind Siliguri", ["bn"], [], AssetPath: "Fonts/HindSiliguri-Regular.ttf"),
        new("Tiro Bangla", "Tiro Bangla", ["bn"], [], AssetPath: "Fonts/TiroBangla-Regular.ttf"),
        new("Baloo Da 2", "Baloo Da 2", ["bn"], [], AssetPath: "Fonts/BalooDa2-VF.ttf"),
        new("Noto Sans Tamil", "Noto Sans Tamil · 无衬线", ["ta"], [], AssetPath: "Fonts/NotoSansTamil-Regular.ttf"),
        new("Noto Sans Tamil Light", "Noto Sans Tamil · 纤细", ["ta"], [], FixedWeight: 300),
        new("Noto Sans Tamil UI", "Noto Sans Tamil UI · 紧凑体", ["ta"], []),
        new("Noto Serif Tamil", "Noto Serif Tamil · 衬线体", ["ta"], []),
        new("Kavivanar", "Kavivanar", ["ta"], [], AssetPath: "Fonts/Kavivanar-Regular.ttf"),
        new("Hind Madurai", "Hind Madurai", ["ta"], [], AssetPath: "Fonts/HindMadurai-Regular.ttf"),
        new("Catamaran", "Catamaran", ["ta"], [], AssetPath: "Fonts/Catamaran-VF.ttf"),
        new("Tiro Tamil", "Tiro Tamil", ["ta"], [], AssetPath: "Fonts/TiroTamil-Regular.ttf"),
        new("Mukta Malar", "Mukta Malar", ["ta"], [], AssetPath: "Fonts/MuktaMalar-Regular.ttf"),
        new("Baloo Thambi 2", "Baloo Thambi 2", ["ta"], [], AssetPath: "Fonts/BalooThambi2-VF.ttf"),
    ]);

    public static IReadOnlyList<DownloadableFontSpec> Downloadable { get; } = Array.AsReadOnly<DownloadableFontSpec>(
    [
        new("ZCOOL KuaiLe", "站酷快乐体", "圆润趣味", ["zh-Hans"],
            "ZCOOLKuaiLe-Regular.ttf", "ofl/zcoolkuaile/ZCOOLKuaiLe-Regular.ttf", 1_515_000),
        new("Zhi Mang Xing", "芝麻行书", "灵动行书", ["zh-Hans"],
            "ZhiMangXing-Regular.ttf", "ofl/zhimangxing/ZhiMangXing-Regular.ttf", 4_063_500),
        new("Liu Jian Mao Cao", "流江毛草", "毛笔草书", ["zh-Hans"],
            "LiuJianMaoCao-Regular.ttf", "ofl/liujianmaocao/LiuJianMaoCao-Regular.ttf", 4_951_800),
        new("Long Cang", "龙藏体", "手写行楷", ["zh-Hans"],
            "LongCang-Regular.ttf", "ofl/longcang/LongCang-Regular.ttf", 5_162_500),
        new("Ma Shan Zheng", "马善政楷书", "豪迈楷书", ["zh-Hans"],
            "MaShanZheng-Regular.ttf", "ofl/mashanzheng/MaShanZheng-Regular.ttf", 5_857_900),
        new("ZCOOL XiaoWei", "站酷小薇体", "优雅衬线", ["zh-Hans"],
            "ZCOOLXiaoWei-Regular.ttf", "ofl/zcoolxiaowei/ZCOOLXiaoWei-Regular.ttf", 6_313_800),
        new("ZCOOL QingKe HuangYou", "站酷庆科黄油体", "可爱粗体", ["zh-Hans", "zh-Hant"],
            "ZCOOLQingKeHuangYou-Regular.ttf", "ofl/zcoolqingkehuangyou/ZCOOLQingKeHuangYou-Regular.ttf", 8_328_700),
        new("LXGW Marker Gothic", "霞鹜漫黑", "漫画黑体", ["zh-Hans", "zh-Hant", "ja"],
            "LXGWMarkerGothic-Regular.ttf", "ofl/lxgwmarkergothic/LXGWMarkerGothic-Regular.ttf", 3_187_400),
        new("Chocolate Classical Sans", "台北黑体古典", "典雅黑体", ["zh-Hans", "zh-Hant", "ja"],
            "ChocolateClassicalSans-Regular.ttf", "ofl/chocolateclassicalsans/ChocolateClassicalSans-Regular.ttf", 12_183_000),
        new("LXGW WenKai Lite", "霞鹜文楷 简体", "温润手写楷体", ["zh-Hans", "zh-Hant", "ja"],
            "LXGWWenKaiLite-Regular.ttf", "fonts/TTF/LXGWWenKaiLite-Regular.ttf", 13_949_500, Repo: "lxgw/LxgwWenKai-Lite@main"),
        new("LXGW WenKai Mono Lite", "霞鹜文楷等宽 简体", "等宽楷体", ["zh-Hans", "zh-Hant", "ja"],
            "LXGWWenKaiMonoLite-Regular.ttf", "fonts/TTF/LXGWWenKaiMonoLite-Regular.ttf", 13_977_900, Repo: "lxgw/LxgwWenKai-Lite@main"),
        new("LXGW WenKai Mono TC", "霞鹜文楷等宽 繁体", "温润等宽楷体", ["zh-Hans", "zh-Hant", "ja"],
            "LXGWWenKaiMonoTC-Regular.ttf", "ofl/lxgwwenkaimonotc/LXGWWenKaiMonoTC-Regular.ttf", 13_122_900),
        new("Noto Sans SC", "思源黑体 简体版", "现代无衬线", ["zh-Hans", "zh-Hant", "ja"],
            "NotoSansSC-Regular.otf", "Sans/SubsetOTF/SC/NotoSansSC-Regular.otf", 8_331_300, Repo: "notofonts/noto-cjk@main"),
        new("Noto Serif SC", "思源宋体 简体版", "典雅宋体", ["zh-Hans", "zh-Hant", "ja"],
            "NotoSerifSC-Regular.otf", "Serif/SubsetOTF/SC/NotoSerifSC-Regular.otf", 11_625_800, Repo: "notofonts/noto-cjk@main"),
        new("WDXL Lubrifont SC", "润植体 简体", "硬朗标题体", ["zh-Hans", "zh-Hant", "ja"],
            "WDXLLubrifontSC-Regular.ttf", "ofl/wdxllubrifontsc/WDXLLubrifontSC-Regular.ttf", 10_344_500),
        new("WDXL Lubrifont TC", "润植体 繁体", "硬朗繁体", ["zh-Hans", "zh-Hant", "ja"],
            "WDXLLubrifontTC-Regular.ttf", "ofl/wdxllubrifonttc/WDXLLubrifontTC-Regular.ttf", 10_345_200),
        new("WDXL Lubrifont JP N", "润植体 日文", "硬朗日文体", ["zh-Hans", "zh-Hant", "ja"],
            "WDXLLubrifontJPN-Regular.ttf", "ofl/wdxllubrifontjpn/WDXLLubrifontJPN-Regular.ttf", 10_344_400),

        new("Huninn", "粉圓體", "圓潤手寫", ["zh-Hant", "ja"],
            "Huninn-Regular.ttf", "ofl/huninn/Huninn-Regular.ttf", 4_684_000),
        new("LXGW WenKai TC", "霞鶩文楷 繁體", "溫潤楷體", ["zh-Hant"],
            "LXGWWenKaiTC-Regular.ttf", "ofl/lxgwwenkaitc/LXGWWenKaiTC-Regular.ttf", 13_110_500),
        new("Iansui", "芫荽體", "手寫硬筆楷", ["zh-Hant", "ja"],
            "Iansui-Regular.ttf", "ofl/iansui/Iansui-Regular.ttf", 9_420_600),
        new("Noto Sans TC", "思源黑體 繁體版", "現代無襯線", ["zh-Hant"],
            "NotoSansTC-Regular.otf", "Sans/SubsetOTF/TC/NotoSansTC-Regular.otf", 5_683_400, Repo: "notofonts/noto-cjk@main"),
        new("Noto Serif TC", "思源宋體 繁體版", "典雅宋體", ["zh-Hant"],
            "NotoSerifTC-Regular.otf", "Serif/SubsetOTF/TC/NotoSerifTC-Regular.otf", 7_936_100, Repo: "notofonts/noto-cjk@main"),
        new("Klee One", "Klee One", "硬筆手寫體", ["zh-Hant", "ja"],
            "KleeOne-Regular.ttf", "ofl/kleeone/KleeOne-Regular.ttf", 8_724_200),
        new("UoqMunThenKhung", "彙文港宋", "復古雕版宋體", ["zh-Hant", "ja"],
            "UoqMunThenKhung-Regular.ttf", "ofl/uoqmunthenkhung/UoqMunThenKhung-Regular.ttf", 4_901_700),

        new("Dela Gothic One", "Dela Gothic", "極太ゴシック", ["zh-Hant", "ja"],
            "DelaGothicOne-Regular.ttf", "ofl/delagothicone/DelaGothicOne-Regular.ttf", 2_508_800),
        new("Zen Maru Gothic", "Zen 丸ゴシック", "やわらか丸文字", ["zh-Hant", "ja"],
            "ZenMaruGothic-Regular.ttf", "ofl/zenmarugothic/ZenMaruGothic-Regular.ttf", 3_832_800),
        new("Yomogi", "よもぎ", "手書きペン字", ["zh-Hant", "ja"],
            "Yomogi-Regular.ttf", "ofl/yomogi/Yomogi-Regular.ttf", 4_045_900),
        new("Kaisei Decol", "解星デコール", "装飾明朝", ["zh-Hant", "ja"],
            "KaiseiDecol-Regular.ttf", "ofl/kaiseidecol/KaiseiDecol-Regular.ttf", 4_503_200),
        new("Kiwi Maru", "キウイ丸", "丸み明朝", ["zh-Hant", "ja"],
            "KiwiMaru-Regular.ttf", "ofl/kiwimaru/KiwiMaru-Regular.ttf", 5_065_600),
        new("Shippori Mincho", "しっぽり明朝", "クラシック明朝", ["zh-Hant", "ja"],
            "ShipporiMincho-Regular.ttf", "ofl/shipporimincho/ShipporiMincho-Regular.ttf", 8_677_300),
        new("Noto Serif JP", "Noto Serif JP", "日文正統明朝", ["zh-Hant", "ja"],
            "NotoSerifJP-Regular.otf", "Serif/SubsetOTF/JP/NotoSerifJP-Regular.otf", 6_210_500, Repo: "notofonts/noto-cjk@main"),
        new("M PLUS 1p", "M PLUS 1p", "現代ゴシック", ["zh-Hant", "ja"],
            "MPLUS1p-Regular.ttf", "ofl/mplus1p/MPLUS1p-Regular.ttf", 1_758_700),
        new("M PLUS Rounded 1c", "M PLUS Rounded 1c", "丸ゴシック", ["zh-Hant", "ja"],
            "MPLUSRounded1c-Regular.ttf", "ofl/mplusrounded1c/MPLUSRounded1c-Regular.ttf", 3_389_600),
        new("BIZ UDPGothic", "BIZ UDPGothic", "ユニバーサル角ゴ", ["zh-Hant", "ja"],
            "BIZUDPGothic-Regular.ttf", "ofl/bizudpgothic/BIZUDPGothic-Regular.ttf", 4_669_700),
        new("BIZ UDPMincho", "BIZ UDPMincho", "ユニバーサル明朝", ["zh-Hant", "ja"],
            "BIZUDPMincho-Regular.ttf", "ofl/bizudpmincho/BIZUDPMincho-Regular.ttf", 6_156_400),
        new("Zen Old Mincho", "Zen Old Mincho", "オールド明朝", ["zh-Hant", "ja"],
            "ZenOldMincho-Regular.ttf", "ofl/zenoldmincho/ZenOldMincho-Regular.ttf", 5_442_500),
        new("Zen Kurenaido", "Zen 紅道", "手書き筆ペン", ["zh-Hant", "ja"],
            "ZenKurenaido-Regular.ttf", "ofl/zenkurenaido/ZenKurenaido-Regular.ttf", 4_303_100),
        new("Kaisei Opti", "解星オプティ", "モダン明朝", ["zh-Hant", "ja"],
            "KaiseiOpti-Regular.ttf", "ofl/kaiseiopti/KaiseiOpti-Regular.ttf", 4_503_000),
        new("Kaisei Tokumin", "解星特ミン", "力強い明朝", ["zh-Hant", "ja"],
            "KaiseiTokumin-Regular.ttf", "ofl/kaiseitokumin/KaiseiTokumin-Regular.ttf", 4_581_700),
        new("Kosugi Maru", "小杉丸ゴシック", "定番丸ゴシック", ["zh-Hant", "ja"],
            "KosugiMaru-Regular.ttf", "apache/kosugimaru/KosugiMaru-Regular.ttf", 3_565_700),
        new("Kosugi", "小杉ゴシック", "スッキリ角ゴ", ["zh-Hant", "ja"],
            "Kosugi-Regular.ttf", "apache/kosugi/Kosugi-Regular.ttf", 2_288_800),
        new("Sawarabi Mincho", "さわらび明朝", "軽やか明朝", ["ja"],
            "SawarabiMincho-Regular.ttf", "ofl/sawarabimincho/SawarabiMincho-Regular.ttf", 3_663_000),
        new("Sawarabi Gothic", "さわらびゴシック", "すっきり角ゴ", ["ja"],
            "SawarabiGothic-Regular.ttf", "ofl/sawarabigothic/SawarabiGothic-Regular.ttf", 1_902_800),
        new("Yuji Syuku", "遊字 秀", "毛筆行書", ["zh-Hant", "ja"],
            "YujiSyuku-Regular.ttf", "ofl/yujisyuku/YujiSyuku-Regular.ttf", 8_430_300),
        new("Yuji Mai", "遊字 舞", "躍動毛筆体", ["zh-Hant", "ja"],
            "YujiMai-Regular.ttf", "ofl/yujimai/YujiMai-Regular.ttf", 8_496_300),
        new("Yuji Boku", "遊字 朴", "素朴な筆文字", ["zh-Hant", "ja"],
            "YujiBoku-Regular.ttf", "ofl/yujiboku/YujiBoku-Regular.ttf", 8_525_600),
        new("Hachi Maru Pop", "はちまるポップ", "かわいいポップ", ["zh-Hant", "ja"],
            "HachiMaruPop-Regular.ttf", "ofl/hachimarupop/HachiMaruPop-Regular.ttf", 4_385_600),
        new("Shippori Antique", "しっぽりアンチック", "漫画アンチック", ["zh-Hant", "ja"],
            "ShipporiAntique-Regular.ttf", "ofl/shipporiantique/ShipporiAntique-Regular.ttf", 7_405_000),
        new("DotGothic16", "DotGothic16", "ピクセルドット", ["zh-Hant", "ja"],
            "DotGothic16-Regular.ttf", "ofl/dotgothic16/DotGothic16-Regular.ttf", 2_069_200),
        new("Reggae One", "Reggae One", "エッジデザイン", ["zh-Hant", "ja"],
            "ReggaeOne-Regular.ttf", "ofl/reggaeone/ReggaeOne-Regular.ttf", 2_153_300),
        new("RocknRoll One", "RocknRoll One", "ポップ見出し", ["zh-Hant", "ja"],
            "RocknRollOne-Regular.ttf", "ofl/rocknrollone/RocknRollOne-Regular.ttf", 2_682_800),
        new("Potta One", "Potta One", "筆ブラッシュ", ["zh-Hant", "ja"],
            "PottaOne-Regular.ttf", "ofl/pottaone/PottaOne-Regular.ttf", 4_918_500),
        new("Rampart One", "Rampart One", "立体アウトライン", ["zh-Hant", "ja"],
            "RampartOne-Regular.ttf", "ofl/rampartone/RampartOne-Regular.ttf", 3_722_400),
        new("Train One", "Train One", "インライン見出し", ["ja"],
            "TrainOne-Regular.ttf", "ofl/trainone/TrainOne-Regular.ttf", 2_152_500),
        new("Stick", "ステッキ", "直線ポップ", ["zh-Hant", "ja"],
            "Stick-Regular.ttf", "ofl/stick/Stick-Regular.ttf", 2_215_000),
        new("Yusei Magic", "油性マジック", "マーカー手書き", ["zh-Hant", "ja"],
            "YuseiMagic-Regular.ttf", "ofl/yuseimagic/YuseiMagic-Regular.ttf", 3_135_000),
        new("Mochiy Pop One", "モッチーポップ", "もちもちポップ", ["zh-Hant", "ja"],
            "MochiyPopOne-Regular.ttf", "ofl/mochiypopone/MochiyPopOne-Regular.ttf", 5_163_900),

        new("Do Hyeon", "도현체", "레트로 타이틀", ["ko"],
            "DoHyeon-Regular.ttf", "ofl/dohyeon/DoHyeon-Regular.ttf", 879_800),
        new("Black Han Sans", "검은고딕", "극태 고딕", ["ko"],
            "BlackHanSans-Regular.ttf", "ofl/blackhansans/BlackHanSans-Regular.ttf", 998_400),
        new("Song Myung", "송명체", "전통 명조", ["ko"],
            "SongMyung-Regular.ttf", "ofl/songmyung/SongMyung-Regular.ttf", 2_035_300),
        new("Jua", "주아체", "손글씨 둥근체", ["ko"],
            "Jua-Regular.ttf", "ofl/jua/Jua-Regular.ttf", 2_119_400),
        new("Nanum Myeongjo", "나눔명조", "단정한 명조", ["ko"],
            "NanumMyeongjo-Regular.ttf", "ofl/nanummyeongjo/NanumMyeongjo-Regular.ttf", 3_058_400),
        new("Gaegu", "개구체", "귀엽고 편안한 손글씨", ["ko"],
            "Gaegu-Regular.ttf", "ofl/gaegu/Gaegu-Regular.ttf", 3_165_800),
        new("Noto Serif KR", "노토 세리프 KR", "정통 명조체", ["ko"],
            "NotoSerifKR-Regular.otf", "Serif/SubsetOTF/KR/NotoSerifKR-Regular.otf", 7_669_000, Repo: "notofonts/noto-cjk@main"),
        new("Gowun Batang", "고운바탕", "따뜻한 바탕체", ["ko"],
            "GowunBatang-Regular.ttf", "ofl/gowunbatang/GowunBatang-Regular.ttf", 8_433_300),
        new("Gowun Dodum", "고운돋움", "부드러운 돋움체", ["ko"],
            "GowunDodum-Regular.ttf", "ofl/gowundodum/GowunDodum-Regular.ttf", 7_229_100),
        new("Hahmlet", "함렛체", "모던 세리프", ["ko"],
            "Hahmlet-VF.ttf", "ofl/hahmlet/Hahmlet%5Bwght%5D.ttf", 3_559_100),
        new("Nanum Gothic", "나눔고딕", "깔끔한 고딕", ["ko"],
            "NanumGothic-Regular.ttf", "ofl/nanumgothic/NanumGothic-Regular.ttf", 2_054_700),
        new("Nanum Pen Script", "나눔손글씨 펜", "펜 손글씨", ["ko"],
            "NanumPenScript-Regular.ttf", "ofl/nanumpenscript/NanumPenScript-Regular.ttf", 3_201_700),
        new("Nanum Brush Script", "나눔손글씨 붓", "붓글씨 캘리", ["ko"],
            "NanumBrushScript-Regular.ttf", "ofl/nanumbrushscript/NanumBrushScript-Regular.ttf", 3_564_800),
        new("Stylish", "스타일리시", "감각적인 명조", ["ko"],
            "Stylish-Regular.ttf", "ofl/stylish/Stylish-Regular.ttf", 10_854_000),
        new("Poor Story", "푸어스토리", "아기자기 손글씨", ["ko"],
            "PoorStory-Regular.ttf", "ofl/poorstory/PoorStory-Regular.ttf", 3_966_800),
        new("Single Day", "싱글데이", "친근한 손글씨", ["ko"],
            "SingleDay-Regular.ttf", "ofl/singleday/SingleDay-Regular.ttf", 816_500),
        new("East Sea Dokdo", "독도체", "힘찬 붓글씨", ["ko"],
            "EastSeaDokdo-Regular.ttf", "ofl/eastseadokdo/EastSeaDokdo-Regular.ttf", 3_178_700),
        new("Gamja Flower", "감자꽃마을", "동글동글 손글씨", ["ko"],
            "GamjaFlower-Regular.ttf", "ofl/gamjaflower/GamjaFlower-Regular.ttf", 12_615_400),
        new("Orbit", "올빗", "모던 테크 고딕", ["ko"],
            "Orbit-Regular.ttf", "ofl/orbit/Orbit-Regular.ttf", 784_500),
        new("Sunflower", "해바라기", "심플 지오메트릭", ["ko"],
            "Sunflower-Light.ttf", "ofl/sunflower/Sunflower-Light.ttf", 758_300),
        new("Hi Melody", "하이멜로디", "귀여운 손글씨", ["ko"],
            "HiMelody-Regular.ttf", "ofl/himelody/HiMelody-Regular.ttf", 12_623_400),
        new("Kirang Haerang", "기랑해랑", "개성 있는 캘리", ["ko"],
            "KirangHaerang-Regular.ttf", "ofl/kiranghaerang/KirangHaerang-Regular.ttf", 5_995_600),
        new("Dokdo", "독도체 모던", "거친 붓터치", ["ko"],
            "Dokdo-Regular.ttf", "ofl/dokdo/Dokdo-Regular.ttf", 2_150_900),
        new("Gugi", "구기체", "직선 레트로", ["ko"],
            "Gugi-Regular.ttf", "ofl/gugi/Gugi-Regular.ttf", 990_900),
        new("Dongle", "동글체", "부드러운 둥근체", ["ko"],
            "Dongle-Regular.ttf", "ofl/dongle/Dongle-Regular.ttf", 4_458_600),
        new("Grandiflora One", "그란디플로라 원", "우아한 세리프", ["ko"],
            "GrandifloraOne-Regular.ttf", "ofl/grandifloraone/GrandifloraOne-Regular.ttf", 2_342_700),
        new("Diphylleia", "산하엽", "서정적 명조", ["ko"],
            "Diphylleia-Regular.ttf", "ofl/diphylleia/Diphylleia-Regular.ttf", 1_947_800),
        new("Gasoek One", "가석체", "임팩트 볼드", ["ko"],
            "GasoekOne-Regular.ttf", "ofl/gasoekone/GasoekOne-Regular.ttf", 1_061_400),
    ]);

    private static readonly IReadOnlyDictionary<string, DownloadableFontSpec> DownloadableById =
        Downloadable.ToDictionary(font => font.Id, IdComparer);

    public static DownloadableFontSpec? FindDownloadable(string? id) =>
        id is null ? null : DownloadableById.GetValueOrDefault(id);

    public static IReadOnlyList<DownloadableFontSpec> GetDownloadableForLanguage(string? languageTag) =>
        languageTag is null ? Downloadable :
            LyricFontLanguages.NormalizeTag(languageTag) is { } tag
                ? Downloadable.Where(font => font.Languages.Contains(tag)).ToArray() : [];

    public static string DisplayName(string? id) => FindBuiltIn(id)?.Name ?? FindDownloadable(id)?.Name ?? id ?? "";

    public static IReadOnlyList<string> BuildMirrorUrls(DownloadableFontSpec spec)
    {
        string[] parts = spec.Repo.Split('@', 2);
        string repository = parts[0];
        string reference = parts.Length == 2 && parts[1].Length > 0 ? parts[1] : "main";
        string mirrorRepository = $"{repository}@{reference}";
        return
        [
            $"https://fastly.jsdelivr.net/gh/{mirrorRepository}/{spec.RepoPath}",
            $"https://cdn.jsdelivr.net/gh/{mirrorRepository}/{spec.RepoPath}",
            $"https://raw.githubusercontent.com/{repository}/{reference}/{spec.RepoPath}"
        ];
    }

    private static readonly IReadOnlyDictionary<string, OverlayFontSpec> ById = BuiltIn.ToDictionary(font => font.Id, IdComparer);

    public static OverlayFontSpec? FindBuiltIn(string? id)
    {
        if (id is null) return null;
        if (IdComparer.Equals(id, "sans-serif-smallcaps")) id = "Carrois Gothic SC";
        return ById.GetValueOrDefault(id);
    }

    public static IReadOnlyList<OverlayFontSpec> FilterForLanguage(string? languageTag, IEnumerable<string> importedIds,
        IEnumerable<string> vendorIds, Func<string, string, bool>? coversLanguage = null, string? currentSelectedId = null,
        IEnumerable<string>? downloadedIds = null)
    {
        var language = languageTag is null ? null : LyricFontLanguages.Get(languageTag);
        var options = new List<OverlayFontSpec>();
        var seen = new HashSet<string>(IdComparer);
        foreach (var font in BuiltIn)
            if (language is null || font.Id.Length == 0 ||
                (font.Languages.Contains(language.Tag) || font.Scripts.Contains(language.Script)) &&
                (!DisplayAndMonoFonts.Contains(font.Id) || coversLanguage?.Invoke(font.Id, language.Tag) != false))
                Add(font);

        foreach (string id in downloadedIds ?? [])
            if (FindDownloadable(id) is { } font && (language is null || font.Languages.Contains(language.Tag)))
                Add(FromDownload(font));

        foreach (string id in importedIds)
            if (FindBuiltIn(id) is null && FindDownloadable(id) is null && !seen.Contains(id) && (language is null || IdComparer.Equals(id, currentSelectedId) ||
                coversLanguage?.Invoke(id, language.Tag) != false))
                Add(External(id));

        foreach (string id in vendorIds)
            if (FindBuiltIn(id) is null && FindDownloadable(id) is null && !seen.Contains(id) && (language is null ||
                (coversLanguage?.Invoke(id, language.Tag) ?? (language.Tag is "zh-Hans" or "zh-Hant"))))
                Add(External(id));

        if (!string.IsNullOrEmpty(currentSelectedId) && !seen.Contains(currentSelectedId))
        {
            var pack = FindDownloadable(currentSelectedId);
            if (language is not null || pack is not null)
                Add((FindBuiltIn(currentSelectedId) ?? (pack is null ? External(currentSelectedId) : FromDownload(pack)))
                    with { Id = currentSelectedId });
        }
        return options;

        void Add(OverlayFontSpec font)
        {
            if (seen.Add(font.Id)) options.Add(font);
        }
    }

    private static OverlayFontSpec FromDownload(DownloadableFontSpec font) => new(font.Id, font.Name, font.Languages, []);

    private static OverlayFontSpec External(string id) => new(id, id, [], []);

    private static OverlayFontSpec Western(string name, string fileName, string[] scripts, string[]? missingLatinTags = null)
    {
        string[] languages = missingLatinTags is null ? [] : LyricFontLanguages.All
            .Where(language => language.Script == "Latn" && !missingLatinTags.Contains(language.Tag))
            .Select(language => language.Tag).ToArray();
        return new(name, name, languages, scripts, AssetPath: $"Fonts/{fileName}");
    }

    private static OverlayFontSpec[] Cjk(string tag, string region, string name, string shortName) =>
    [
        new($"Noto Sans CJK {region}", $"思源黑体 · {name}", [tag], []),
        new($"Noto Sans CJK {region} Thin", $"思源黑体 · 极细（{shortName}）", [tag], [], FixedWeight: 100),
        new($"Noto Sans CJK {region} Light", $"思源黑体 · 纤细（{shortName}）", [tag], [], FixedWeight: 250),
        new($"Noto Sans CJK {region} Medium", $"思源黑体 · 中等（{shortName}）", [tag], [], FixedWeight: 500),
        new($"Noto Sans CJK {region} Bold", $"思源黑体 · 粗体（{shortName}）", [tag], [], FixedWeight: 700),
        new($"Noto Sans CJK {region} Black", $"思源黑体 · 粗黑（{shortName}）", [tag], [], FixedWeight: 850),
        new($"Noto Serif CJK {region}", $"思源宋体 · {name}", [tag], []),
        new($"Noto Serif CJK {region} Light", $"思源宋体 · 纤细（{shortName}）", [tag], [], FixedWeight: 300),
        new($"Noto Serif CJK {region} Bold", $"思源宋体 · 粗体（{shortName}）", [tag], [], FixedWeight: 700),
        new($"Noto Serif CJK {region} Black", $"思源宋体 · 特粗（{shortName}）", [tag], [], FixedWeight: 900),
    ];
}

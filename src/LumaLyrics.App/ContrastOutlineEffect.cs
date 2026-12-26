using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using LumaLyrics.Infrastructure;

namespace LumaLyrics.App;

internal sealed class ContrastOutlineEffect : ShaderEffect
{
    const string Source = """
        sampler2D glyph : register(s0);
        float4 outlineColor : register(c0);
        float outlineRadius : register(c1);
        float outlineOpacity : register(c2);
        float haloRadius : register(c3);
        float4 ddxDdy : register(c4);
        float haloOpacity : register(c5);

        float alphaAt(float2 uv) { return tex2D(glyph, uv).a; }

        float4 main(float2 uv : TEXCOORD0) : COLOR0
        {
            float4 ink = tex2D(glyph, uv);
            float2 pixel = float2(length(ddxDdy.xy), length(ddxDdy.zw));
            float2 radius = pixel * outlineRadius;
            float edge = 0;
            [unroll] for (int i = 0; i < 12; ++i)
            {
                float angle = i * 0.523598776;
                float2 dir = float2(cos(angle), sin(angle));
                edge = max(edge, alphaAt(uv + radius * dir));
            }
            if (outlineRadius > 1.5)
            {
                [unroll] for (int j = 0; j < 6; ++j)
                {
                    float angle = (j + 0.5) * 1.047197551;
                    edge = max(edge, alphaAt(uv + radius * 0.5 * float2(cos(angle), sin(angle))));
                }
            }
            float halo = 0;
            if (haloOpacity > 0)
            {
                [unroll] for (int k = 0; k < 8; ++k)
                {
                    float angle = k * 0.785398163;
                    halo += alphaAt(uv + pixel * haloRadius * float2(cos(angle), sin(angle)));
                }
                halo *= haloOpacity / 8;
            }
            float stroke = edge * outlineOpacity;
            float behind = (stroke + halo * (1 - stroke)) * (1 - ink.a);
            return ink + float4(outlineColor.rgb, 1) * behind;
        }
        """;

    static readonly PixelShader? Shader = Compile();
    internal static bool IsAvailable => Shader is not null && RenderCapability.IsPixelShaderVersionSupported(3, 0);
    internal static string? CompileError => compilationFailure ??
        (IsAvailable ? null : "Pixel shader 3.0 unavailable on the current rendering device.");
    static string? compilationFailure;

    static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(ContrastOutlineEffect), 0);
    static readonly DependencyProperty OutlineColorProperty = Constant(nameof(OutlineColor), Colors.Black, 0);
    static readonly DependencyProperty OutlineRadiusPxProperty = Constant(nameof(OutlineRadiusPx), 0d, 1);
    static readonly DependencyProperty OutlineOpacityProperty = Constant(nameof(OutlineOpacity), 0d, 2);
    static readonly DependencyProperty HaloRadiusPxProperty = Constant(nameof(HaloRadiusPx), 0d, 3);
    static readonly DependencyProperty HaloOpacityProperty = Constant(nameof(HaloOpacity), 0d, 5);

    static DependencyProperty Constant<T>(string name, T value, int register) =>
        DependencyProperty.Register(name, typeof(T), typeof(ContrastOutlineEffect),
            new UIPropertyMetadata(value, PixelShaderConstantCallback(register)));

    internal Color OutlineColor => (Color)GetValue(OutlineColorProperty);
    internal double OutlineRadiusPx => (double)GetValue(OutlineRadiusPxProperty);
    internal double OutlineOpacity => (double)GetValue(OutlineOpacityProperty);
    internal double HaloRadiusPx => (double)GetValue(HaloRadiusPxProperty);
    internal double HaloOpacity => (double)GetValue(HaloOpacityProperty);

    readonly OverlayTextProtection settings;
    readonly double scale;
    internal bool Matches(OverlayTextProtection protection, double dpiScale) => settings == protection && scale == dpiScale;
    protected override Freezable CreateInstanceCore() => new ContrastOutlineEffect(settings, scale);

    internal ContrastOutlineEffect(OverlayTextProtection protection, double dpiScale)
    {
        settings = protection;
        scale = dpiScale;
        PixelShader = Shader;
        DdxUvDdyUvRegisterIndex = 4;
        PaddingLeft = PaddingRight = PaddingTop = PaddingBottom =
            Math.Ceiling(Math.Max(protection.OutlineRadiusDip, protection.HaloRadiusDip)) + 2;
        UpdateShaderValue(InputProperty);
        SetValue(OutlineColorProperty, protection.UseLightOutline ? Colors.White : Colors.Black);
        SetValue(OutlineRadiusPxProperty, protection.OutlineRadiusDip * dpiScale);
        SetValue(OutlineOpacityProperty, protection.OutlineOpacity);
        SetValue(HaloRadiusPxProperty, protection.HaloRadiusDip * dpiScale);
        SetValue(HaloOpacityProperty, protection.HaloOpacity);
        // The default black and zero-valued constants may not fire a change callback.
        UpdateShaderValue(OutlineColorProperty);
        UpdateShaderValue(OutlineRadiusPxProperty);
        UpdateShaderValue(OutlineOpacityProperty);
        UpdateShaderValue(HaloRadiusPxProperty);
        UpdateShaderValue(HaloOpacityProperty);
    }

    static PixelShader? Compile()
    {
        nint code = 0, messages = 0;
        try
        {
            byte[] source = Encoding.ASCII.GetBytes(Source);
            int hr = D3DCompile(source, (nuint)source.Length, null, 0, 0, "main", "ps_3_0", 0, 0, out code, out messages);
            if (hr < 0)
            {
                compilationFailure = messages == 0 ? $"D3DCompile 0x{hr:X8}" : Encoding.UTF8.GetString(ReadBlob(messages)).TrimEnd('\0');
                return null;
            }
            var shader = new PixelShader();
            using var stream = new MemoryStream(ReadBlob(code));
            shader.SetStreamSource(stream);
            shader.Freeze();
            return shader;
        }
        catch (Exception ex)
        {
            compilationFailure = ex.Message;
            return null;
        }
        finally
        {
            if (messages != 0) Marshal.Release(messages);
            if (code != 0) Marshal.Release(code);
        }
    }

    delegate nint BlobGetter(nint blob);
    static byte[] ReadBlob(nint blob)
    {
        // ID3DBlob::GetBufferPointer and GetBufferSize follow IUnknown.
        nint Get(int slot) => Marshal.GetDelegateForFunctionPointer<BlobGetter>(
            Marshal.ReadIntPtr(Marshal.ReadIntPtr(blob), slot * IntPtr.Size))(blob);
        var bytes = new byte[checked((int)Get(4))];
        Marshal.Copy(Get(3), bytes, 0, bytes.Length);
        return bytes;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    static extern int D3DCompile(byte[] source, nuint length, string? sourceName, nint defines, nint include,
        string entry, string target, uint flags, uint flags2, out nint code, out nint errors);
}

using System.Runtime.InteropServices;
using LumaLyrics.Infrastructure;
using static LumaLyrics.App.D3D11Native;

namespace LumaLyrics.App;

// Opt-in Route 2 GPU liquid refraction engine (D3D11 + DXGI Desktop Duplication + HLSL SDF refraction/dispersion).
// All captured desktop regions live strictly inside transient GPU VRAM textures and are never saved or transmitted.
internal sealed class LiquidRefractionEngine : IDisposable
{
    internal const int CaptureMarginPx = 32;
    private const int LumWidth = 8;
    private const int LumHeight = 2;

    const string FullscreenVsHlsl = """
        struct VSOut {
            float4 pos : SV_POSITION;
            float2 uv  : TEXCOORD0;
        };
        VSOut main(uint id : SV_VertexID) {
            VSOut o;
            float2 p = float2((id << 1) & 2, id & 2);
            o.uv = p;
            o.pos = float4(p.x * 2.0 - 1.0, 1.0 - p.y * 2.0, 0.0, 1.0);
            return o;
        }
        """;

    const string RefractionPsHlsl = """
        Texture2D bgTex : register(t0);
        SamplerState bgSamp : register(s0);

        cbuffer Params : register(b0) {
            float2 outSize;
            float2 srcSize;
            float2 srcOffset;
            float cornerRadius;
            float blurSigma;
            float refractionPx;
            float dispersionPx;
            float rimBandPx;
            float saturation;
            float specularStrength;
            float tintOpacity;
            float2 lightPos;
            float3 tintColor;
            float pad0;
        };

        float sdRoundedBox(float2 p, float2 halfSize, float r) {
            float2 q = abs(p) - halfSize + r;
            return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
        }

        float2 sdRoundedNormal(float2 p, float2 halfSize, float r) {
            float e = 1.0;
            float dx = sdRoundedBox(p + float2(e, 0), halfSize, r) - sdRoundedBox(p - float2(e, 0), halfSize, r);
            float dy = sdRoundedBox(p + float2(0, e), halfSize, r) - sdRoundedBox(p - float2(0, e), halfSize, r);
            float2 g = float2(dx, dy);
            float len = length(g);
            return len > 1e-4 ? g / len : float2(0, -1);
        }

        float3 sampleOptical(float2 uv, float2 pxStep, float sigma) {
            if (sigma < 0.25) return bgTex.Sample(bgSamp, uv).rgb;
            float r1 = sigma * 0.55;
            float r2 = sigma * 1.15;
            float3 sum = bgTex.Sample(bgSamp, uv).rgb * 0.20;
            float total = 0.20;
            [unroll] for (int i = 0; i < 8; i++) {
                float a = i * 0.785398163;
                float2 d = float2(cos(a), sin(a)) * pxStep;
                sum += bgTex.Sample(bgSamp, uv + d * r1).rgb * 0.065;
                total += 0.065;
            }
            [unroll] for (int j = 0; j < 12; j++) {
                float a = (j + 0.5) * 0.523598776;
                float2 d = float2(cos(a), sin(a)) * pxStep;
                sum += bgTex.Sample(bgSamp, uv + d * r2).rgb * 0.023;
                total += 0.023;
            }
            return sum / total;
        }

        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float2 px = uv * outSize;
            float2 halfSize = outSize * 0.5;
            float2 local = px - halfSize;
            float r = min(cornerRadius, min(halfSize.x, halfSize.y));
            float d = sdRoundedBox(local, halfSize, r);
            float alpha = saturate(0.5 - d);
            if (alpha <= 0.001) return float4(0, 0, 0, 0);

            float distIn = max(0.0, -d);
            float rimT = saturate(1.0 - distIn / max(rimBandPx, 1.0));
            // Smooth convex bevel curve: flat clear center, strong optical refraction at the rim.
            float curve = rimT * rimT * (3.0 - 2.0 * rimT);
            float2 n = sdRoundedNormal(local, halfSize, r);

            float2 pxStep = 1.0 / max(srcSize, float2(1.0, 1.0));
            float2 basePx = srcOffset + px;
            float2 refractDir = -n;
            float2 shift = refractDir * (curve * refractionPx);

            // Chromatic dispersion splits R/G/B along the surface normal near curved edges.
            float2 dispVec = refractDir * (curve * dispersionPx);
            float2 uvR = (basePx + shift - dispVec) * pxStep;
            float2 uvG = (basePx + shift) * pxStep;
            float2 uvB = (basePx + shift + dispVec) * pxStep;

            float colR = sampleOptical(uvR, pxStep, blurSigma).r;
            float colG = sampleOptical(uvG, pxStep, blurSigma).g;
            float colB = sampleOptical(uvB, pxStep, blurSigma).b;
            float3 rgb = float3(colR, colG, colB);

            // Subtle Rec.709 saturation boost for clear glass brilliance.
            float lum = dot(rgb, float3(0.2126, 0.7152, 0.0722));
            rgb = saturate(lerp(float3(lum, lum, lum), rgb, saturation));

            // Light material tint blend (keeps backdrop crisp inside).
            rgb = lerp(rgb, tintColor, tintOpacity);

            // Fresnel specular rim and directional light/meniscus depth.
            float2 lDir = normalize((lightPos - 0.5) * float2(1.2, 1.0) - float2(0.25, 0.35));
            float keyAlign = saturate(dot(n, lDir) * 0.5 + 0.5);
            float oppAlign = saturate(dot(n, -lDir) * 0.5 + 0.5);
            float outerRim = saturate(1.0 - distIn / 2.2);
            float innerBevel = saturate(1.0 - abs(distIn - 3.5) / 2.5);
            float meniscus = saturate(1.0 - abs(distIn - 6.5) / 5.0);

            float highlight = (outerRim * lerp(0.18, 0.95, keyAlign) + innerBevel * 0.30 * keyAlign) * specularStrength;
            float shade = meniscus * 0.16 * oppAlign * specularStrength;
            rgb = saturate(rgb + highlight.xxx - shade.xxx);

            return float4(rgb * alpha, alpha);
        }
        """;

    const string LuminancePsHlsl = """
        Texture2D bgTex : register(t0);
        SamplerState bgSamp : register(s0);
        cbuffer LumParams : register(b0) {
            float2 srcSize;
            float2 srcOffset;
            float2 regionSize;
            float2 pad;
        };
        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float2 basePx = srcOffset + uv * regionSize;
            float2 step = 1.0 / max(srcSize, float2(1.0, 1.0));
            float3 sum = 0;
            [unroll] for (int dy = -1; dy <= 1; dy++) {
                [unroll] for (int dx = -1; dx <= 1; dx++) {
                    sum += bgTex.Sample(bgSamp, (basePx + float2(dx, dy) * (regionSize * float2(0.03, 0.12))) * step).rgb;
                }
            }
            return float4(sum / 9.0, 1.0);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    struct RefractionConstants
    {
        public float OutW, OutH, SrcW, SrcH;
        public float SrcOffX, SrcOffY, CornerRadius, BlurSigma;
        public float RefractionPx, DispersionPx, RimBandPx, Saturation;
        public float SpecularStrength, TintOpacity, LightX, LightY;
        public float TintR, TintG, TintB, Pad0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LumConstants
    {
        public float SrcW, SrcH, SrcOffX, SrcOffY;
        public float RegionW, RegionH, Pad0, Pad1;
    }

    static readonly object ShaderLock = new();
    static byte[]? vsBytecode, psBytecode, lumPsBytecode;
    static string? shaderCompileError;
    static bool shadersCompiled;

    internal static bool IsShaderAvailable
    {
        get { EnsureShaders(); return shaderCompileError == null; }
    }

    internal static string? ShaderCompileError
    {
        get { EnsureShaders(); return shaderCompileError; }
    }

    static void EnsureShaders()
    {
        lock (ShaderLock)
        {
            if (shadersCompiled) return;
            shadersCompiled = true;
            vsBytecode = CompileShader(FullscreenVsHlsl, "main", "vs_4_0", out var vsErr);
            if (vsErr != null) { shaderCompileError = vsErr; return; }
            psBytecode = CompileShader(RefractionPsHlsl, "main", "ps_4_0", out var psErr);
            if (psErr != null) { shaderCompileError = psErr; return; }
            lumPsBytecode = CompileShader(LuminancePsHlsl, "main", "ps_4_0", out var lumErr);
            if (lumErr != null) { shaderCompileError = lumErr; return; }
            shaderCompileError = null;
        }
    }

    nint device, context, vs, ps, lumPs, sampler, cbParams, cbLum;
    nint swapChain, swapChainRtv;
    nint bgTex, bgSrv;
    nint lumTex, lumRtv, lumStaging;
    nint duplication, dupMonitor;
    NativeRect dupBounds;
    int bgW, bgH;
    int swapW, swapH;
    uint bgFormat = DXGI_FORMAT_B8G8R8A8_UNORM;
    bool hasCapturedFrame;
    bool disposed;

    internal nint SwapChain => swapChain;
    internal long CapturedFrames { get; private set; }
    internal long RenderedFrames { get; private set; }
    internal RegionLuminanceSummary? LatestLuminance { get; private set; }
    internal string? LastError { get; private set; }

    internal bool TryInitialize(out LiquidRefractionFallbackReason reason)
    {
        reason = LiquidRefractionFallbackReason.None;
        if (device != 0) return true;
        if (!IsShaderAvailable)
        {
            LastError = ShaderCompileError;
            reason = LiquidRefractionFallbackReason.RenderError;
            return false;
        }
        try
        {
            uint[] levels = [D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0];
            int hr = D3D11CreateDevice(0, D3D_DRIVER_TYPE_HARDWARE, 0, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                levels, (uint)levels.Length, D3D11_SDK_VERSION, out device, out _, out context);
            if (hr < 0)
            {
                LastError = $"D3D11CreateDevice 0x{hr:X8}";
                reason = LiquidRefractionFallbackReason.DeviceLost;
                DisposeResources();
                return false;
            }
            CheckHr(DeviceCreateVertexShader(device, vsBytecode!, out vs), "CreateVertexShader");
            CheckHr(DeviceCreatePixelShader(device, psBytecode!, out ps), "CreatePixelShader");
            CheckHr(DeviceCreatePixelShader(device, lumPsBytecode!, out lumPs), "CreatePixelShader(Lum)");

            var sampDesc = new SamplerDesc
            {
                Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR,
                AddressU = D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressV = D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressW = D3D11_TEXTURE_ADDRESS_CLAMP,
                MaxAnisotropy = 1,
                MaxLOD = float.MaxValue
            };
            CheckHr(DeviceCreateSampler(device, ref sampDesc, out sampler), "CreateSamplerState");

            var cbDesc = new BufferDesc
            {
                ByteWidth = (uint)Marshal.SizeOf<RefractionConstants>(),
                Usage = D3D11_USAGE_DEFAULT,
                BindFlags = D3D11_BIND_CONSTANT_BUFFER
            };
            CheckHr(DeviceCreateBuffer(device, ref cbDesc, out cbParams), "CreateBuffer(Params)");

            var lumCbDesc = new BufferDesc
            {
                ByteWidth = (uint)Marshal.SizeOf<LumConstants>(),
                Usage = D3D11_USAGE_DEFAULT,
                BindFlags = D3D11_BIND_CONSTANT_BUFFER
            };
            CheckHr(DeviceCreateBuffer(device, ref lumCbDesc, out cbLum), "CreateBuffer(Lum)");

            var lumDesc = new Texture2DDesc
            {
                Width = LumWidth,
                Height = LumHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new() { Count = 1, Quality = 0 },
                Usage = D3D11_USAGE_DEFAULT,
                BindFlags = D3D11_BIND_RENDER_TARGET
            };
            CheckHr(DeviceCreateTexture2D(device, ref lumDesc, 0, out lumTex), "CreateTexture2D(Lum)");
            CheckHr(DeviceCreateRtv(device, lumTex, out lumRtv), "CreateRtv(Lum)");

            var stageDesc = lumDesc;
            stageDesc.Usage = D3D11_USAGE_STAGING;
            stageDesc.BindFlags = 0;
            stageDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            CheckHr(DeviceCreateTexture2D(device, ref stageDesc, 0, out lumStaging), "CreateTexture2D(LumStaging)");

            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            reason = LiquidRefractionFallbackReason.RenderError;
            DisposeResources();
            return false;
        }
    }

    internal bool EnsureSwapChain(int width, int height, out bool recreated, out LiquidRefractionFallbackReason reason)
    {
        recreated = false;
        reason = LiquidRefractionFallbackReason.None;
        if (device == 0)
        {
            reason = LiquidRefractionFallbackReason.DeviceLost;
            return false;
        }
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (swapChain != 0 && swapW == width && swapH == height) return true;
        try
        {
            if (swapChain == 0)
            {
                nint dxgiDev = 0, adapter = 0, factory2 = 0;
                try
                {
                    CheckHr(QueryInterface(device, IID_IDXGIDevice, out dxgiDev), "QI(IDXGIDevice)");
                    CheckHr(DxgiDeviceGetAdapter(dxgiDev, out adapter), "GetAdapter");
                    CheckHr(DxgiObjectGetParent(adapter, IID_IDXGIFactory2, out factory2), "GetParent(IDXGIFactory2)");
                    var desc = new SwapChainDesc1
                    {
                        Width = (uint)width,
                        Height = (uint)height,
                        Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                        SampleDesc = new() { Count = 1, Quality = 0 },
                        BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT,
                        BufferCount = 2,
                        Scaling = DXGI_SCALING_STRETCH,
                        SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
                        AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED
                    };
                    CheckHr(DxgiFactory2CreateSwapChainForComposition(factory2, device, ref desc, out swapChain),
                        "CreateSwapChainForComposition");
                    recreated = true;
                }
                finally
                {
                    SafeRelease(ref factory2);
                    SafeRelease(ref adapter);
                    SafeRelease(ref dxgiDev);
                }
            }
            else
            {
                SafeRelease(ref swapChainRtv);
                CheckHr(DxgiSwapChainResizeBuffers(swapChain, 2, (uint)width, (uint)height, DXGI_FORMAT_B8G8R8A8_UNORM, 0),
                    "ResizeBuffers");
            }
            nint backBuffer = 0;
            try
            {
                CheckHr(DxgiSwapChainGetBuffer(swapChain, 0, IID_ID3D11Texture2D, out backBuffer), "GetBuffer");
                CheckHr(DeviceCreateRtv(device, backBuffer, out swapChainRtv), "CreateRtv(SwapChain)");
            }
            finally { SafeRelease(ref backBuffer); }
            swapW = width;
            swapH = height;
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            reason = ex.HResult is DXGI_ERROR_DEVICE_REMOVED or DXGI_ERROR_DEVICE_RESET
                ? LiquidRefractionFallbackReason.DeviceLost
                : LiquidRefractionFallbackReason.RenderError;
            return false;
        }
    }

    internal bool CaptureAndRender(
        nint hwnd,
        int winLeft,
        int winTop,
        int winWidth,
        int winHeight,
        float cornerRadiusPx,
        float lightX,
        float lightY,
        OverlayAppearance appearance,
        bool computeLuminance,
        out LiquidRefractionFallbackReason fallbackReason)
    {
        fallbackReason = LiquidRefractionFallbackReason.None;
        if (device == 0 || swapChain == 0 || swapChainRtv == 0)
        {
            fallbackReason = LiquidRefractionFallbackReason.DeviceLost;
            return false;
        }

        nint monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (!EnsureDuplication(monitor, out fallbackReason))
            return false;

        int srcLeft = Math.Max(dupBounds.Left, winLeft - CaptureMarginPx);
        int srcTop = Math.Max(dupBounds.Top, winTop - CaptureMarginPx);
        int srcRight = Math.Min(dupBounds.Right, winLeft + winWidth + CaptureMarginPx);
        int srcBottom = Math.Min(dupBounds.Bottom, winTop + winHeight + CaptureMarginPx);
        int cropW = Math.Max(1, srcRight - srcLeft);
        int cropH = Math.Max(1, srcBottom - srcTop);
        int offX = winLeft - srcLeft;
        int offY = winTop - srcTop;

        nint resource = 0;
        nint tex = 0;
        bool frameAcquired = false;
        bool protectedMaskedOut = false;
        try
        {
            int hr = DxgiDupAcquireNextFrame(duplication, 0, out var info, out resource);
            if (hr == DXGI_ERROR_WAIT_TIMEOUT)
            {
                if (!hasCapturedFrame)
                {
                    // First frame not ready yet — wait for next tick without reporting an error.
                    return true;
                }
            }
            else if (hr < 0)
            {
                LastError = $"AcquireNextFrame 0x{hr:X8}";
                ReleaseDuplication();
                fallbackReason = hr is DXGI_ERROR_DEVICE_REMOVED or DXGI_ERROR_DEVICE_RESET
                    ? LiquidRefractionFallbackReason.DeviceLost
                    : LiquidRefractionFallbackReason.CaptureUnavailable;
                return false;
            }
            else
            {
                frameAcquired = true;
                // DXGI sets ProtectedContentMaskedOut for both real DRM blackout and our own
                // WDA_EXCLUDEFROMCAPTURE window; verify below whether the sampled crop is blacked out.
                protectedMaskedOut = info.ProtectedContentMaskedOut != 0;
                CheckHr(QueryInterface(resource, IID_ID3D11Texture2D, out tex), "QI(DesktopTex2D)");
                Texture2DGetDesc(tex, out var desc);
                EnsureBgTexture(cropW, cropH, desc.Format);

                var box = new Box
                {
                    Left = (uint)Math.Clamp(srcLeft - dupBounds.Left, 0, (int)desc.Width - 1),
                    Top = (uint)Math.Clamp(srcTop - dupBounds.Top, 0, (int)desc.Height - 1),
                    Front = 0,
                    Right = (uint)Math.Clamp(srcRight - dupBounds.Left, 1, (int)desc.Width),
                    Bottom = (uint)Math.Clamp(srcBottom - dupBounds.Top, 1, (int)desc.Height),
                    Back = 1
                };
                if (box.Right > box.Left && box.Bottom > box.Top)
                {
                    ContextCopySubresourceRegion(context, bgTex, 0, 0, tex, ref box);
                    hasCapturedFrame = true;
                    CapturedFrames++;
                }
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            ReleaseDuplication();
            fallbackReason = ex.HResult is DXGI_ERROR_DEVICE_REMOVED or DXGI_ERROR_DEVICE_RESET
                ? LiquidRefractionFallbackReason.DeviceLost
                : LiquidRefractionFallbackReason.CaptureUnavailable;
            return false;
        }
        finally
        {
            SafeRelease(ref tex);
            SafeRelease(ref resource);
            if (frameAcquired && duplication != 0) DxgiDupReleaseFrame(duplication);
        }

        if (!hasCapturedFrame || bgSrv == 0) return true;

        try
        {
            if (protectedMaskedOut || computeLuminance)
            {
                var lum = ComputeRegionLuminanceGpu(bgSrv, bgW, bgH, offX, offY, winWidth, winHeight, appearance, out bool allBlack);
                if (protectedMaskedOut && allBlack)
                {
                    LastError = "ProtectedContentBlackFrame";
                    fallbackReason = LiquidRefractionFallbackReason.DrmBlackFrame;
                    return false;
                }
                LatestLuminance = lum;
            }
            RenderInternal(swapChainRtv, swapW, swapH, bgSrv, bgW, bgH, offX, offY, cornerRadiusPx, lightX, lightY, appearance);
            int presentHr = DxgiSwapChainPresent(swapChain, 0, 0);
            if (presentHr < 0)
            {
                LastError = $"Present 0x{presentHr:X8}";
                fallbackReason = presentHr is DXGI_ERROR_DEVICE_REMOVED or DXGI_ERROR_DEVICE_RESET
                    ? LiquidRefractionFallbackReason.DeviceLost
                    : LiquidRefractionFallbackReason.RenderError;
                return false;
            }
            RenderedFrames++;
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            fallbackReason = LiquidRefractionFallbackReason.RenderError;
            return false;
        }
    }

    internal byte[] RenderOffscreenBgra(
        byte[] bgraSource,
        int srcWidth,
        int srcHeight,
        int outWidth,
        int outHeight,
        int offsetX,
        int offsetY,
        float cornerRadiusPx,
        float lightX,
        float lightY,
        OverlayAppearance appearance,
        out RegionLuminanceSummary luminance)
    {
        if (!TryInitialize(out var reason))
            throw new InvalidOperationException($"D3D11 init failed ({reason}): {LastError}");

        nint srcTex = 0, srcSrv = 0, rtTex = 0, rtView = 0, staging = 0;
        try
        {
            var srcDesc = new Texture2DDesc
            {
                Width = (uint)srcWidth,
                Height = (uint)srcHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new() { Count = 1, Quality = 0 },
                Usage = D3D11_USAGE_DEFAULT,
                BindFlags = D3D11_BIND_SHADER_RESOURCE
            };
            CheckHr(DeviceCreateTexture2D(device, ref srcDesc, bgraSource, (uint)(srcWidth * 4), out srcTex), "CreateSrcTex");
            CheckHr(DeviceCreateSrv(device, srcTex, out srcSrv), "CreateSrcSrv");

            var rtDesc = new Texture2DDesc
            {
                Width = (uint)outWidth,
                Height = (uint)outHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT_B8G8R8A8_UNORM,
                SampleDesc = new() { Count = 1, Quality = 0 },
                Usage = D3D11_USAGE_DEFAULT,
                BindFlags = D3D11_BIND_RENDER_TARGET
            };
            CheckHr(DeviceCreateTexture2D(device, ref rtDesc, 0, out rtTex), "CreateRtTex");
            CheckHr(DeviceCreateRtv(device, rtTex, out rtView), "CreateRtView");

            var stageDesc = rtDesc;
            stageDesc.Usage = D3D11_USAGE_STAGING;
            stageDesc.BindFlags = 0;
            stageDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            CheckHr(DeviceCreateTexture2D(device, ref stageDesc, 0, out staging), "CreateStaging");

            RenderInternal(rtView, outWidth, outHeight, srcSrv, srcWidth, srcHeight, offsetX, offsetY, cornerRadiusPx, lightX, lightY, appearance);
            luminance = ComputeRegionLuminanceGpu(srcSrv, srcWidth, srcHeight, offsetX, offsetY, outWidth, outHeight, appearance, out _);

            ContextCopyResource(context, staging, rtTex);
            CheckHr(ContextMap(context, staging, D3D11_MAP_READ, out var mapped), "Map(Offscreen)");
            try
            {
                var result = new byte[outWidth * outHeight * 4];
                int dstStride = outWidth * 4;
                for (int y = 0; y < outHeight; y++)
                    Marshal.Copy(mapped.Data + y * (int)mapped.RowPitch, result, y * dstStride, dstStride);
                return result;
            }
            finally { ContextUnmap(context, staging); }
        }
        finally
        {
            SafeRelease(ref staging);
            SafeRelease(ref rtView);
            SafeRelease(ref rtTex);
            SafeRelease(ref srcSrv);
            SafeRelease(ref srcTex);
        }
    }

    void RenderInternal(
        nint rtv,
        int outW,
        int outH,
        nint srv,
        int srcW,
        int srcH,
        int offX,
        int offY,
        float cornerRadiusPx,
        float lightX,
        float lightY,
        OverlayAppearance appearance)
    {
        var p = LiquidRefractionPolicy.ComputeParameters(appearance);
        var tint = OverlaySurface.ColorOf(appearance.Background);
        var constants = new RefractionConstants
        {
            OutW = outW,
            OutH = outH,
            SrcW = srcW,
            SrcH = srcH,
            SrcOffX = offX,
            SrcOffY = offY,
            CornerRadius = cornerRadiusPx,
            BlurSigma = p.BlurSigmaPx,
            RefractionPx = p.RefractionStrengthPx,
            DispersionPx = p.DispersionPx,
            RimBandPx = p.RimBandPx,
            Saturation = p.Saturation,
            SpecularStrength = p.SpecularStrength,
            TintOpacity = p.TintOpacity,
            LightX = lightX,
            LightY = lightY,
            TintR = tint.R / 255f,
            TintG = tint.G / 255f,
            TintB = tint.B / 255f
        };
        ContextUpdateConstantBuffer(context, cbParams, ref constants);
        ContextOmSetRenderTarget(context, rtv);
        ContextClearRtv(context, rtv, 0, 0, 0, 0);
        ContextRsSetViewport(context, outW, outH);
        ContextIaSetInputLayout(context, 0);
        ContextIaSetTopology(context, D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ContextVsSetShader(context, vs);
        ContextPsSetShader(context, ps);
        ContextPsSetConstantBuffer(context, cbParams);
        ContextPsSetSamplers(context, sampler);
        ContextPsSetShaderResources(context, srv);
        ContextDraw(context, 3);
    }

    RegionLuminanceSummary ComputeRegionLuminanceGpu(
        nint srv,
        int srcW,
        int srcH,
        int offX,
        int offY,
        int regionW,
        int regionH,
        OverlayAppearance appearance,
        out bool allBlack)
    {
        allBlack = false;
        var lumConst = new LumConstants
        {
            SrcW = srcW,
            SrcH = srcH,
            SrcOffX = offX,
            SrcOffY = offY,
            RegionW = Math.Max(1, regionW),
            RegionH = Math.Max(1, regionH)
        };
        ContextUpdateConstantBuffer(context, cbLum, ref lumConst);
        ContextOmSetRenderTarget(context, lumRtv);
        ContextRsSetViewport(context, LumWidth, LumHeight);
        ContextIaSetInputLayout(context, 0);
        ContextIaSetTopology(context, D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ContextVsSetShader(context, vs);
        ContextPsSetShader(context, lumPs);
        ContextPsSetConstantBuffer(context, cbLum);
        ContextPsSetSamplers(context, sampler);
        ContextPsSetShaderResources(context, srv);
        ContextDraw(context, 3);

        ContextCopyResource(context, lumStaging, lumTex);
        int hr = ContextMap(context, lumStaging, D3D11_MAP_READ, out var mapped);
        if (hr < 0) return new(0.5, 0.5, 0.5, 0.5, 0);
        try
        {
            var pixels = new byte[LumWidth * LumHeight * 4];
            int rowBytes = LumWidth * 4;
            for (int y = 0; y < LumHeight; y++)
                Marshal.Copy(mapped.Data + y * (int)mapped.RowPitch, pixels, y * rowBytes, rowBytes);
            allBlack = IsAllBlackFrame(pixels);
            return LiquidRefractionPolicy.EvaluateRegionLuminance(pixels, LumWidth, LumHeight, appearance);
        }
        finally { ContextUnmap(context, lumStaging); }
    }

    static bool IsAllBlackFrame(ReadOnlySpan<byte> bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
            if (bgra[i] > 2 || bgra[i + 1] > 2 || bgra[i + 2] > 2) return false;
        return bgra.Length >= 4;
    }

    bool EnsureDuplication(nint targetMonitor, out LiquidRefractionFallbackReason reason)
    {
        reason = LiquidRefractionFallbackReason.None;
        if (duplication != 0 && dupMonitor == targetMonitor) return true;
        ReleaseDuplication();

        nint dxgiDev = 0, adapter = 0;
        try
        {
            CheckHr(QueryInterface(device, IID_IDXGIDevice, out dxgiDev), "QI(IDXGIDevice)");
            CheckHr(DxgiDeviceGetAdapter(dxgiDev, out adapter), "GetAdapter");

            for (uint i = 0; i < 16; i++)
            {
                nint output = 0, output1 = 0;
                try
                {
                    if (DxgiAdapterEnumOutputs(adapter, i, out output) == DXGI_ERROR_NOT_FOUND) break;
                    if (DxgiOutputGetDesc(output, out var desc) < 0) continue;
                    if (targetMonitor != 0 && desc.Monitor != targetMonitor) continue;
                    if (QueryInterface(output, IID_IDXGIOutput1, out output1) < 0) continue;
                    int hr = DxgiOutput1DuplicateOutput(output1, device, out duplication);
                    if (hr < 0)
                    {
                        LastError = $"DuplicateOutput 0x{hr:X8}";
                        reason = hr is DXGI_ERROR_UNSUPPORTED or DXGI_ERROR_ACCESS_DENIED or E_ACCESSDENIED
                            ? LiquidRefractionFallbackReason.CaptureUnavailable
                            : LiquidRefractionFallbackReason.CaptureUnavailable;
                        return false;
                    }
                    dupMonitor = desc.Monitor;
                    dupBounds = desc.DesktopCoordinates;
                    hasCapturedFrame = false;
                    return true;
                }
                finally
                {
                    SafeRelease(ref output1);
                    SafeRelease(ref output);
                }
            }
            LastError = "Matching DXGI output not found";
            reason = LiquidRefractionFallbackReason.CaptureUnavailable;
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            reason = LiquidRefractionFallbackReason.CaptureUnavailable;
            return false;
        }
        finally
        {
            SafeRelease(ref adapter);
            SafeRelease(ref dxgiDev);
        }
    }

    void EnsureBgTexture(int width, int height, uint format)
    {
        if (bgTex != 0 && bgW == width && bgH == height && bgFormat == format) return;
        SafeRelease(ref bgSrv);
        SafeRelease(ref bgTex);
        var desc = new Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDesc = new() { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE_DEFAULT,
            BindFlags = D3D11_BIND_SHADER_RESOURCE
        };
        CheckHr(DeviceCreateTexture2D(device, ref desc, 0, out bgTex), "CreateTexture2D(Bg)");
        CheckHr(DeviceCreateSrv(device, bgTex, out bgSrv), "CreateSrv(Bg)");
        bgW = width;
        bgH = height;
        bgFormat = format;
        hasCapturedFrame = false;
    }

    void ReleaseDuplication()
    {
        SafeRelease(ref duplication);
        dupMonitor = 0;
        hasCapturedFrame = false;
    }

    static void CheckHr(int hr, string operation)
    {
        if (hr < 0) throw new COMException($"{operation} failed (0x{hr:X8})", hr);
    }

    void DisposeResources()
    {
        ReleaseDuplication();
        SafeRelease(ref bgSrv);
        SafeRelease(ref bgTex);
        SafeRelease(ref swapChainRtv);
        SafeRelease(ref swapChain);
        SafeRelease(ref lumStaging);
        SafeRelease(ref lumRtv);
        SafeRelease(ref lumTex);
        SafeRelease(ref cbLum);
        SafeRelease(ref cbParams);
        SafeRelease(ref sampler);
        SafeRelease(ref lumPs);
        SafeRelease(ref ps);
        SafeRelease(ref vs);
        SafeRelease(ref context);
        SafeRelease(ref device);
        swapW = swapH = bgW = bgH = 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        DisposeResources();
    }
}

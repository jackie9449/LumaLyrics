using System.Runtime.InteropServices;
using System.Numerics;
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

    // Evaluate the lens in upright display pixels; only this final lookup rotates to raw DXGI pixels.
    const string OrientedUvHlsl = """
        float2 uprightUv(float2 p, float2 size, float rot) {
            if(rot==2) return float2(p.y,size.y-p.x)/size;
            if(rot==3) return 1.0-p/size;
            if(rot==4) return float2(size.x-p.y,p.x)/size;
            return p/size;
        }
        """ + "\n";

    // Same order as Android DrawLens: true separable Gaussian on the upright content
    // (tile mode Clamp), followed by the RuntimeShader-equivalent RGB lookup. Paired
    // bilinear samples are algebraically equivalent to the discrete Gaussian weights.
    const string BlurPsHlsl = OrientedUvHlsl + """
        Texture2D scene : register(t0);
        SamplerState sceneSamp : register(s0);
        cbuffer BlurParams : register(b0) {
            float2 inSize; float2 outSize;
            float2 offset; float rotation; float pairCount;
            float2 axis; float centerWeight; float pad;
            float4 pairs[16];
        };
        float3 sceneAt(float2 p) {
            float2 s=offset+clamp(p,0.5,outSize-0.5);
            return scene.SampleLevel(sceneSamp,uprightUv(s,inSize,rotation),0).rgb;
        }
        float4 main(float4 pos:SV_POSITION,float2 uv:TEXCOORD0):SV_TARGET {
            float3 c=sceneAt(pos.xy)*centerWeight;
            [loop] for(int i=0;i<(int)pairCount;i++){
                float2 d=axis*pairs[i].x;
                c+=(sceneAt(pos.xy+d)+sceneAt(pos.xy-d))*pairs[i].y;
            }
            return float4(c,1.0);
        }
        """;

    // Exact RGB crop comparison between desktop generations. No pixels ever leave
    // VRAM for change detection. Occlusion counts only non-discarded samples.
    const string ComparePsHlsl = """
        Texture2D oldScene:register(t0);
        Texture2D newScene:register(t1);
        float4 main(float4 pos:SV_POSITION,float2 uv:TEXCOORD0):SV_TARGET {
            int3 p=int3(int2(pos.xy),0);
            if(all(oldScene.Load(p).rgb==newScene.Load(p).rgb))discard;
            return float4(1,1,1,1);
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
            float minBevelPx;
            float saturation;
            float rotation;
            float fade; float2 pad;
        };

        float sdRoundedBox(float2 p, float2 halfSize, float r) {
            float2 q = abs(p) - halfSize + r;
            return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
        }

        float3 soft(float2 p) {
            return bgTex.SampleLevel(bgSamp,clamp(p,0.5,outSize-0.5)/outSize,0).rgb;
        }

        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float2 px=pos.xy; // SV_POSITION uses upper-left pixel centres.
            float2 b=outSize*.5, p=px-b;
            float r=min(cornerRadius,min(b.x,b.y));
            float2 q=abs(p)-b+r;
            float d=sdRoundedBox(p,b,r);
            float alpha=saturate(.5-d);
            if(alpha<=.001) return 0;
            float2 g=(q.x>0 || q.y>0)?max(q,0.0):(q.x>q.y?float2(1,0):float2(0,1));
            float2 n=sign(p)*(g/max(length(g),.001));
            // Android bottom dock: 1.03x zoom, 42% bevel, 2.1 power, RGB separation and cool lift.
            float bevel=max(.001,min(min(outSize.x,outSize.y)*.42,max(r*1.15,minBevelPx)));
            if(r>0.001)bevel=min(bevel,r); // taper the entire band before the curvature centre
            float t=saturate(1.0+d/bevel);
            // Bound the slope of the outside colour channel on shallow overlays. A stripe
            // must never reverse direction near an edge at maximum intensity/high DPI.
            float total=refractionPx+dispersionPx;
            float zoom=1.0+.03*fade;
            // Keep the Android curve until its slope would fold an edge.
            // Continue tangent to that curve rather than reducing the whole lens:
            // on narrow capsules this retains substantially more curved glass depth.
            float slopeLimit=bevel*.92/zoom;
            float transition=pow(saturate(slopeLimit/max(total*2.1,.001)),1.0/1.1);
            float curve=t<=transition?pow(t,2.1):pow(transition,2.1)+
                (t-transition)*slopeLimit/max(total,.001);
            float2 centre=b+p/zoom-n*(curve*refractionPx), split=n*(curve*dispersionPx);
            float3 rgb=t<=.001 ? soft(centre) : float3(soft(centre-split).r,soft(centre).g,soft(centre+split).b);
            float lum=dot(rgb,float3(.2126,.7152,.0722));
            rgb=saturate(lerp(lum.xxx,rgb,saturation));
            rgb=saturate(rgb+float3(.06,.08,.10)*t*t*t*fade);
            return float4(rgb * alpha, alpha);
        }
        """;

    const string LuminancePsHlsl = OrientedUvHlsl + """
        Texture2D bgTex : register(t0);
        SamplerState bgSamp : register(s0);
        cbuffer LumParams : register(b0) {
            float2 srcSize;
            float2 srcOffset;
            float2 regionSize;
            float rotation; float pad;
        };
        float4 main(float4 pos : SV_POSITION, float2 uv : TEXCOORD0) : SV_TARGET {
            float2 basePx = srcOffset + uv * regionSize;
            float3 sum = 0;
            [unroll] for (int dy = -1; dy <= 1; dy++) {
                [unroll] for (int dx = -1; dx <= 1; dx++) {
                    sum += bgTex.Sample(bgSamp, uprightUv(basePx + float2(dx, dy) * (regionSize * float2(0.03, 0.12)), srcSize, rotation)).rgb;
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
        public float RefractionPx, DispersionPx, MinBevelPx, Saturation;
        public float Rotation, Fade, Pad1, Pad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BlurConstants
    {
        public float InW,InH,OutW,OutH,OffsetX,OffsetY,Rotation,PairCount;
        public float AxisX,AxisY,CenterWeight,Pad;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=16)]
        public Vector4[] Pairs;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LumConstants
    {
        public float SrcW, SrcH, SrcOffX, SrcOffY;
        public float RegionW, RegionH, Rotation, Pad1;
    }

    static readonly object ShaderLock = new();
    static byte[]? vsBytecode, psBytecode, lumPsBytecode,blurPsBytecode,comparePsBytecode;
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
            blurPsBytecode=CompileShader(BlurPsHlsl,"main","ps_4_0",out var blurErr);
            if(blurErr!=null){shaderCompileError=blurErr;return;}
            comparePsBytecode=CompileShader(ComparePsHlsl,"main","ps_4_0",out var compareErr);
            if(compareErr!=null){shaderCompileError=compareErr;return;}
            shaderCompileError = null;
        }
    }

    nint device, context, vs, ps, lumPs, sampler, cbParams, cbLum;
    nint swapChain, swapChainRtv;
    nint bgTex, bgSrv, candidateTex,candidateSrv,compareTex,compareRtv,compareQuery;
    nint blurPs,comparePs,cbBlur,blurHTex,blurHSrv,blurHRtv,blurVTex,blurVSrv,blurVRtv;
    int blurW,blurH;
    float kernelSigma=-1,centerWeight;
    int pairCount;
    readonly Vector4[] kernelPairs=new Vector4[16];
    bool comparisonPending,candidateProtected,sceneProtected;
    long sceneGeneration;
    (long Generation,int W,int H,int X,int Y,int CropLeft,int CropTop,float Radius,float Dpi,LiquidRefractionParameters Parameters,double Fade)? lastPresented;
    long lastProbeTick;
    bool luminancePending,luminancePendingProtected;
    (int Left,int Top,int Right,int Bottom)? luminanceCrop;
    OverlayAppearance? luminanceAppearance;
    internal bool FrameMatchesPlacement {get;private set;}
    internal long UniqueFrames {get;private set;}
    internal long LuminanceGeneration {get;private set;}

    nint lumTex, lumRtv, lumStaging;
    nint duplication, dupMonitor;
    NativeRect dupBounds;
    int dupRotation=1;
    (int Left,int Top,int Right,int Bottom)? capturedCrop;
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
            CheckHr(DeviceCreatePixelShader(device,blurPsBytecode!,out blurPs),"CreatePixelShader(Blur)");
            CheckHr(DeviceCreatePixelShader(device,comparePsBytecode!,out comparePs),"CreatePixelShader(Compare)");
            CheckHr(DeviceCreateOcclusionQuery(device,out compareQuery),"CreateQuery(Compare)");
            var blurCbDesc=new BufferDesc{ByteWidth=(uint)Marshal.SizeOf<BlurConstants>(),
                Usage=D3D11_USAGE_DEFAULT,BindFlags=D3D11_BIND_CONSTANT_BUFFER};
            CheckHr(DeviceCreateBuffer(device,ref blurCbDesc,out cbBlur),"CreateBuffer(Blur)");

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
                ContextOmSetRenderTarget(context,0);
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
            lastPresented=null;FrameMatchesPlacement=false;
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
        float dpiScale,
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

        int margin=(int)Math.Ceiling(CaptureMarginPx*dpiScale);
        int srcLeft=Math.Max(dupBounds.Left,winLeft-margin),srcTop=Math.Max(dupBounds.Top,winTop-margin);
        int srcRight=Math.Min(dupBounds.Right,winLeft+winWidth+margin),srcBottom=Math.Min(dupBounds.Bottom,winTop+winHeight+margin);
        var requestedCrop=(srcLeft,srcTop,srcRight,srcBottom);
        FrameMatchesPlacement=false;
        try
        {
            // Poll the previous asynchronous GPU comparison before acquiring the next
            // DXGI frame; a static scene never re-presents just because our own HWND drew.
            CompleteComparison();
            if(!comparisonPending)
            {
                nint resource=0,tex=0;
                bool acquired=false;
                try
                {
                    int hr=DxgiDupAcquireNextFrame(duplication,0,out var info,out resource);
                    if(hr!=DXGI_ERROR_WAIT_TIMEOUT)
                    {
                        if(hr<0)
                        {
                            LastError=$"AcquireNextFrame 0x{hr:X8}";ReleaseDuplication();
                            fallbackReason=hr is DXGI_ERROR_DEVICE_REMOVED or DXGI_ERROR_DEVICE_RESET
                                ? LiquidRefractionFallbackReason.DeviceLost:LiquidRefractionFallbackReason.CaptureUnavailable;
                            return false;
                        }
                        acquired=true;
                        // Cursor-only metadata does not change any glass source pixel.
                        if(!hasCapturedFrame || capturedCrop!=requestedCrop || info.LastPresentTime!=0)
                        {
                            CheckHr(QueryInterface(resource,IID_ID3D11Texture2D,out tex),"QI(DesktopTex2D)");
                            Texture2DGetDesc(tex,out var desc);
                            var crop=RawCrop(srcLeft-dupBounds.Left,srcTop-dupBounds.Top,srcRight-dupBounds.Left,
                                srcBottom-dupBounds.Top,(int)desc.Width,(int)desc.Height,dupRotation);
                            if(crop.Left<0 || crop.Top<0 || crop.Right>desc.Width || crop.Bottom>desc.Height
                                || crop.Right<=crop.Left || crop.Bottom<=crop.Top)
                            {
                                LastError="Invalid desktop capture crop";fallbackReason=LiquidRefractionFallbackReason.CaptureUnavailable;
                                return false;
                            }
                            EnsureBgTexture(crop.Right-crop.Left,crop.Bottom-crop.Top,desc.Format);
                            var box=new Box{Left=(uint)crop.Left,Top=(uint)crop.Top,Right=(uint)crop.Right,
                                Bottom=(uint)crop.Bottom,Front=0,Back=1};
                            ContextPsSetTwoShaderResources(context,0,0);
                            if(!hasCapturedFrame || capturedCrop!=requestedCrop)
                            {
                                ContextCopySubresourceRegion(context,bgTex,0,0,tex,ref box);
                                capturedCrop=requestedCrop;hasCapturedFrame=true;
                                sceneProtected=info.ProtectedContentMaskedOut!=0;
                                sceneGeneration++;UniqueFrames++;
                            }
                            else
                            {
                                ContextCopySubresourceRegion(context,candidateTex,0,0,tex,ref box);
                                candidateProtected=info.ProtectedContentMaskedOut!=0;
                                BeginComparison();
                            }
                            CapturedFrames++;
                        }
                    }
                }
                finally
                {
                    SafeRelease(ref tex);SafeRelease(ref resource);
                    if(acquired && duplication!=0)DxgiDupReleaseFrame(duplication);
                }
            }

            if(!hasCapturedFrame || bgSrv==0 || capturedCrop is not {} cc)return true;
            // A cached generation can follow a drag within the margin. Never stretch an
            // old crop onto a moved window, and never show regions outside the captured monitor.
            if(winLeft<cc.Left || winTop<cc.Top || winLeft+winWidth>cc.Right || winTop+winHeight>cc.Bottom)
                return true;
            int offX=winLeft-cc.Left,offY=winTop-cc.Top;
            var key=(sceneGeneration,winWidth,winHeight,offX,offY,cc.Left,cc.Top,cornerRadiusPx,dpiScale,
                LiquidRefractionPolicy.ComputeParameters(appearance),appearance.BackgroundEffectOpacity());
            var now=Environment.TickCount64;
            if(luminancePending && TryReadLuminanceProbe(out var summary,out bool black))
            {
                bool relevant=luminanceCrop==capturedCrop;
                if(relevant && luminancePendingProtected && black)
                {
                    LastError="ProtectedContentBlackFrame";
                    fallbackReason=LiquidRefractionFallbackReason.DrmBlackFrame;return false;
                }
                if(relevant){LatestLuminance=summary;LuminanceGeneration++;}
            }
            if(!luminancePending && (computeLuminance || sceneProtected) &&
                (LatestLuminance is null || now-lastProbeTick>=350 || luminanceCrop!=capturedCrop))
            {
                BeginLuminanceProbe(bgSrv,bgW,bgH,offX,offY,winWidth,winHeight,appearance,dupRotation);
                luminancePending=true;luminancePendingProtected=sceneProtected;luminanceCrop=capturedCrop;
                luminanceAppearance=appearance;lastProbeTick=now;
                ContextFlush(context);
            }
            // Protected content (including WDA exclusion) is not shown until a first
            // non-black sample is back. Afterwards probes are non-blocking and throttled.
            if(sceneProtected && LatestLuminance is null)return true;
            if(lastPresented==key)
            {
                FrameMatchesPlacement=true;return true;
            }
            RenderInternal(swapChainRtv,swapW,swapH,bgSrv,bgW,bgH,offX,offY,cornerRadiusPx,dpiScale,dupRotation,appearance);
            int presentHr=DxgiSwapChainPresent(swapChain,0,DXGI_PRESENT_DO_NOT_WAIT);
            if(presentHr==DXGI_ERROR_WAS_STILL_DRAWING)
            {
                // Keep the previous valid presentation while DWM catches up. Retry only
                // the latest generation; never block the WPF dispatcher waiting for it.
                FrameMatchesPlacement=lastPresented is {} previous &&
                    previous.W==winWidth && previous.H==winHeight && previous.X==offX && previous.Y==offY &&
                    previous.CropLeft==cc.Left && previous.CropTop==cc.Top;
                return true;
            }
            if(presentHr<0)
            {
                LastError=$"Present 0x{presentHr:X8}";
                fallbackReason=presentHr is DXGI_ERROR_DEVICE_REMOVED or DXGI_ERROR_DEVICE_RESET
                    ? LiquidRefractionFallbackReason.DeviceLost:LiquidRefractionFallbackReason.RenderError;return false;
            }
            RenderedFrames++;lastPresented=key;FrameMatchesPlacement=true;LastError=null;
            return true;
        }
        catch(Exception ex)
        {
            LastError=ex.Message;ReleaseDuplication();
            fallbackReason=ex.HResult is DXGI_ERROR_DEVICE_REMOVED or DXGI_ERROR_DEVICE_RESET
                ? LiquidRefractionFallbackReason.DeviceLost:LiquidRefractionFallbackReason.RenderError;
            return false;
        }
    }

    void BeginComparison()
    {
        if(compareQuery==0)CheckHr(DeviceCreateOcclusionQuery(device,out compareQuery),"CreateQuery(Compare)");
        PreparePass(compareRtv,bgW,bgH,comparePs);
        ContextPsSetTwoShaderResources(context,bgSrv,candidateSrv);
        ContextBeginQuery(context,compareQuery);
        ContextDraw(context,3);
        ContextEndQuery(context,compareQuery);
        ContextPsSetTwoShaderResources(context,0,0);
        comparisonPending=true;
        ContextFlush(context); // submit the asynchronous query even on an idle desktop
    }

    void CompleteComparison()
    {
        if(!comparisonPending)return;
        int hr=ContextReadOcclusionQuery(context,compareQuery,out var changed);
        if(hr==1)return; // S_FALSE means the GPU is still working; never wait.
        CheckHr(hr,"ReadCropComparison");
        comparisonPending=false;
        sceneProtected=candidateProtected;
        if(changed==0)return;
        (bgTex,candidateTex)=(candidateTex,bgTex);
        (bgSrv,candidateSrv)=(candidateSrv,bgSrv);
        sceneGeneration++;UniqueFrames++;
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
        float dpiScale,
        int rotation,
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

            RenderInternal(rtView, outWidth, outHeight, srcSrv, srcWidth, srcHeight, offsetX, offsetY, cornerRadiusPx, dpiScale, rotation, appearance);
            luminance = ComputeRegionLuminanceGpu(srcSrv, srcWidth, srcHeight, offsetX, offsetY, outWidth, outHeight, appearance, rotation, out _);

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
        float dpiScale,
        int rotation,
        OverlayAppearance appearance)
    {
        var p = LiquidRefractionPolicy.ComputeParameters(appearance);
        float fade=(float)appearance.BackgroundEffectOpacity();
        var constants = new RefractionConstants
        {
            OutW = outW,
            OutH = outH,
            SrcW = srcW,
            SrcH = srcH,
            SrcOffX = offX,
            SrcOffY = offY,
            CornerRadius = cornerRadiusPx,
            BlurSigma=LiquidRefractionPolicy.AndroidBlurSigmaPx(p.BlurRadiusDip*dpiScale)*fade,
            RefractionPx=p.RefractionStrengthPx*dpiScale*fade,
            DispersionPx=p.DispersionPx*dpiScale*fade,
            MinBevelPx=p.RimBandPx*dpiScale,
            Saturation=1+(p.Saturation-1)*fade,
            Rotation=rotation,Fade=fade
        };
        EnsureBlurTargets(outW,outH);
        EnsureGaussianKernel(constants.BlurSigma);
        var blur=new BlurConstants{InW=srcW,InH=srcH,OutW=outW,OutH=outH,
            OffsetX=offX,OffsetY=offY,Rotation=rotation,PairCount=pairCount,
            AxisX=1,CenterWeight=centerWeight,Pairs=kernelPairs};
        BlurPass(blurHRtv,srv,ref blur);
        blur.InW=outW;blur.InH=outH;blur.OffsetX=blur.OffsetY=0;blur.Rotation=1;blur.AxisX=0;blur.AxisY=1;
        BlurPass(blurVRtv,blurHSrv,ref blur);
        PreparePass(rtv,outW,outH,ps);
        ContextUpdateConstantBuffer(context,cbParams,ref constants);
        ContextPsSetConstantBuffer(context,cbParams);
        ContextPsSetShaderResources(context,blurVSrv);
        ContextDraw(context,3);
        ContextPsSetTwoShaderResources(context,0,0);
    }

    void PreparePass(nint rtv,int width,int height,nint shader)
    {
        ContextPsSetTwoShaderResources(context,0,0);
        ContextOmSetRenderTarget(context,rtv);
        ContextRsSetViewport(context,width,height);
        ContextIaSetInputLayout(context,0);
        ContextIaSetTopology(context,D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ContextVsSetShader(context,vs);ContextPsSetShader(context,shader);
        ContextPsSetSamplers(context,sampler);
    }
    void BlurPass(nint rtv,nint srv,ref BlurConstants blur)
    {
        PreparePass(rtv,(int)blur.OutW,(int)blur.OutH,blurPs);
        ContextUpdateConstantBuffer(context,cbBlur,ref blur);
        ContextPsSetConstantBuffer(context,cbBlur);
        ContextPsSetShaderResources(context,srv);
        ContextDraw(context,3);
        ContextPsSetTwoShaderResources(context,0,0);
    }
    void EnsureGaussianKernel(float sigma)
    {
        if(kernelSigma==sigma)return;
        kernelSigma=sigma;
        pairCount=0;centerWeight=1;
        if(sigma<.15f)return;
        int radius=Math.Clamp((int)Math.Ceiling(3*sigma),1,32);
        var weights=new float[radius+1];
        weights[0]=1;float total=1;
        for(int i=1;i<=radius;i++){weights[i]=MathF.Exp(-i*i/(2*sigma*sigma));total+=2*weights[i];}
        centerWeight=1/total;pairCount=0;
        Array.Clear(kernelPairs);
        for(int i=1;i<=radius;i+=2)
        {
            float a=weights[i],b=i<radius?weights[i+1]:0,weight=a+b;
            if(weight>1e-10f)kernelPairs[pairCount++]=new Vector4(i+b/weight,weight/total,0,0);
        }
    }
    void EnsureBlurTargets(int w,int h)
    {
        if(blurHTex!=0 && blurW==w && blurH==h)return;
        ContextOmSetRenderTarget(context,0);
        SafeRelease(ref blurHRtv);SafeRelease(ref blurHSrv);SafeRelease(ref blurHTex);
        SafeRelease(ref blurVRtv);SafeRelease(ref blurVSrv);SafeRelease(ref blurVTex);
        var desc=new Texture2DDesc{Width=(uint)w,Height=(uint)h,MipLevels=1,ArraySize=1,
            Format=DXGI_FORMAT_B8G8R8A8_UNORM,SampleDesc=new(){Count=1},
            Usage=D3D11_USAGE_DEFAULT,BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET};
        CheckHr(DeviceCreateTexture2D(device,ref desc,0,out blurHTex),"CreateTexture2D(BlurH)");
        CheckHr(DeviceCreateSrv(device,blurHTex,out blurHSrv),"CreateSrv(BlurH)");
        CheckHr(DeviceCreateRtv(device,blurHTex,out blurHRtv),"CreateRtv(BlurH)");
        CheckHr(DeviceCreateTexture2D(device,ref desc,0,out blurVTex),"CreateTexture2D(BlurV)");
        CheckHr(DeviceCreateSrv(device,blurVTex,out blurVSrv),"CreateSrv(BlurV)");
        CheckHr(DeviceCreateRtv(device,blurVTex,out blurVRtv),"CreateRtv(BlurV)");
        blurW=w;blurH=h;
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
        int rotation,
        out bool allBlack)
    {
        BeginLuminanceProbe(srv,srcW,srcH,offX,offY,regionW,regionH,appearance,rotation);
        return ReadLuminance(appearance,0,out allBlack)??new(0.5,0.5,0.5,0.5,0);
    }

    void BeginLuminanceProbe(nint srv,int srcW,int srcH,int offX,int offY,int regionW,int regionH,
        OverlayAppearance appearance,int rotation)
    {
        var lumConst = new LumConstants
        {
            SrcW = srcW,
            SrcH = srcH,
            SrcOffX = offX,
            SrcOffY = offY,
            RegionW = Math.Max(1, regionW),
            RegionH = Math.Max(1, regionH),
            Rotation = rotation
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

        ContextCopyResource(context,lumStaging,lumTex);
        ContextPsSetTwoShaderResources(context,0,0);
    }
    bool TryReadLuminanceProbe(out RegionLuminanceSummary summary,out bool allBlack)
    {
        var result=ReadLuminance(luminanceAppearance!,D3D11_MAP_FLAG_DO_NOT_WAIT,out allBlack);
        summary=result??new(.5,.5,.5,.5,0);
        if(result is null)return false;
        luminancePending=false;return true;
    }
    RegionLuminanceSummary? ReadLuminance(OverlayAppearance appearance,uint flags,out bool allBlack)
    {
        allBlack=false;
        int hr=ContextMap(context,lumStaging,D3D11_MAP_READ,out var mapped,flags);
        if(hr==DXGI_ERROR_WAS_STILL_DRAWING)return null;
        CheckHr(hr,"Map(Luminance)");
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
                    dupRotation = desc.Rotation;
                    capturedCrop = null;
                    hasCapturedFrame = false;LatestLuminance=null;lastPresented=null;FrameMatchesPlacement=false;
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

    // Invert the DXGI display rotation for a half-open rectangle. Pixel centres and the
    // adaptive brightness pass use the same orientation as this source rectangle.
    internal static (int Left,int Top,int Right,int Bottom) RawCrop(int l,int t,int r,int b,int w,int h,int rotation) =>
        rotation switch { 2 => (t,h-r,b,h-l), 3 => (w-r,h-b,w-l,h-t), 4 => (w-b,l,w-t,r), _ => (l,t,r,b) };

    void EnsureBgTexture(int width, int height, uint format)
    {
        if (bgTex != 0 && bgW == width && bgH == height && bgFormat == format) return;
        ContextPsSetTwoShaderResources(context,0,0);ContextOmSetRenderTarget(context,0);
        SafeRelease(ref bgSrv);SafeRelease(ref bgTex);
        SafeRelease(ref candidateSrv);SafeRelease(ref candidateTex);SafeRelease(ref compareRtv);SafeRelease(ref compareTex);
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
        CheckHr(DeviceCreateSrv(device,bgTex,out bgSrv),"CreateSrv(Bg)");
        CheckHr(DeviceCreateTexture2D(device,ref desc,0,out candidateTex),"CreateTexture2D(Candidate)");
        CheckHr(DeviceCreateSrv(device,candidateTex,out candidateSrv),"CreateSrv(Candidate)");
        desc.BindFlags=D3D11_BIND_RENDER_TARGET;
        CheckHr(DeviceCreateTexture2D(device,ref desc,0,out compareTex),"CreateTexture2D(Compare)");
        CheckHr(DeviceCreateRtv(device,compareTex,out compareRtv),"CreateRtv(Compare)");
        bgW = width;
        bgH = height;
        bgFormat = format;
        hasCapturedFrame = false;
    }

    void ReleaseDuplication()
    {
        SafeRelease(ref duplication);
        dupMonitor = 0;
        hasCapturedFrame=false;capturedCrop=null;lastPresented=null;FrameMatchesPlacement=false;LatestLuminance=null;
        if(comparisonPending){
            // Releasing a pending query never waits for it. A fresh device query will
            // be used for the new output; old command-list references retire on GPU.
            SafeRelease(ref compareQuery);comparisonPending=false;
        }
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
        SafeRelease(ref candidateSrv);SafeRelease(ref candidateTex);
        SafeRelease(ref compareRtv);SafeRelease(ref compareTex);SafeRelease(ref compareQuery);
        SafeRelease(ref blurHRtv);SafeRelease(ref blurHSrv);SafeRelease(ref blurHTex);
        SafeRelease(ref blurVRtv);SafeRelease(ref blurVSrv);SafeRelease(ref blurVTex);
        SafeRelease(ref cbBlur);SafeRelease(ref blurPs);SafeRelease(ref comparePs);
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

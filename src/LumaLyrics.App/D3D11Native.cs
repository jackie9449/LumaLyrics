using System.Runtime.InteropServices;
using System.Text;

namespace LumaLyrics.App;

// Zero-unsafe D3D11 / DXGI / DirectComposition vtable interop for opt-in Route 2 liquid refraction.
internal static class D3D11Native
{
    internal const uint WDA_NONE = 0x0;
    internal const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    internal const uint MONITOR_DEFAULTTONEAREST = 0x2;

    internal const uint D3D_DRIVER_TYPE_HARDWARE = 1;
    internal const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    internal const uint D3D11_SDK_VERSION = 7;
    internal const uint D3D_FEATURE_LEVEL_11_1 = 0xb100;
    internal const uint D3D_FEATURE_LEVEL_11_0 = 0xb000;
    internal const uint D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST = 4;

    internal const uint DXGI_FORMAT_R8G8B8A8_UNORM = 28;
    internal const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    internal const uint DXGI_USAGE_RENDER_TARGET_OUTPUT = 0x20;
    internal const uint DXGI_SCALING_STRETCH = 0;
    internal const uint DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL = 3;
    internal const uint DXGI_ALPHA_MODE_PREMULTIPLIED = 1;

    internal const uint D3D11_USAGE_DEFAULT = 0;
    internal const uint D3D11_USAGE_STAGING = 3;
    internal const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
    internal const uint D3D11_BIND_RENDER_TARGET = 0x20;
    internal const uint D3D11_BIND_CONSTANT_BUFFER = 0x4;
    internal const uint D3D11_CPU_ACCESS_READ = 0x20000;
    internal const uint D3D11_FILTER_MIN_MAG_MIP_LINEAR = 0x15;
    internal const uint D3D11_TEXTURE_ADDRESS_CLAMP = 3;
    internal const uint D3D11_MAP_READ = 1;
    internal const uint D3D11_MAP_FLAG_DO_NOT_WAIT = 0x100000;
    internal const uint DXGI_PRESENT_DO_NOT_WAIT = 0x8;
    internal const int DXGI_ERROR_WAS_STILL_DRAWING = unchecked((int)0x887A000A);
    internal const uint D3D11_QUERY_OCCLUSION = 1;
    internal const uint D3D11_ASYNC_GETDATA_DONOTFLUSH = 1;


    internal const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    internal const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    internal const int DXGI_ERROR_ACCESS_DENIED = unchecked((int)0x887A002B);
    internal const int DXGI_ERROR_DEVICE_REMOVED = unchecked((int)0x887A0005);
    internal const int DXGI_ERROR_DEVICE_RESET = unchecked((int)0x887A0007);
    internal const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
    internal const int DXGI_ERROR_UNSUPPORTED = unchecked((int)0x887A0004);
    internal const int E_ACCESSDENIED = unchecked((int)0x80070005);

    internal static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    internal static readonly Guid IID_IDXGIFactory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
    internal static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    internal static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [ComImport, Guid("25297D5C-3AD4-4C9C-B5CF-E36A38512330"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ICompositorInterop
    {
        [PreserveSig] int CreateCompositionSurfaceForHandle(nint swapChain, out nint result);
        [PreserveSig] int CreateCompositionSurfaceForSwapChain(nint swapChain, out nint result);
        [PreserveSig] int CreateGraphicsDevice(nint renderingDevice, out nint result);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SampleDesc { public uint Count, Quality; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SwapChainDesc1
    {
        public uint Width, Height, Format;
        public int Stereo;
        public SampleDesc SampleDesc;
        public uint BufferUsage, BufferCount, Scaling, SwapEffect, AlphaMode, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Texture2DDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format;
        public SampleDesc SampleDesc;
        public uint Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SamplerDesc
    {
        public uint Filter, AddressU, AddressV, AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy, ComparisonFunc;
        public float BorderR, BorderG, BorderB, BorderA, MinLOD, MaxLOD;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct QueryDesc { public uint Query, MiscFlags; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BufferDesc
    {
        public uint ByteWidth, Usage, BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SubresourceData
    {
        public nint SysMem;
        public uint SysMemPitch, SysMemSlicePitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Viewport
    {
        public float TopLeftX, TopLeftY, Width, Height, MinDepth, MaxDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Box
    {
        public uint Left, Top, Front, Right, Bottom, Back;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MappedSubresource
    {
        public nint Data;
        public uint RowPitch, DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct OutputDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public NativeRect DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public nint Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OutduplPointerPosition
    {
        public NativePoint Position;
        public int Visible;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct OutduplFrameInfo
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public OutduplPointerPosition PointerPosition;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    internal static extern int D3D11CreateDevice(
        nint adapter, uint driverType, nint software, uint flags,
        uint[] featureLevels, uint featureLevelsCount, uint sdkVersion,
        out nint device, out uint featureLevel, out nint immediateContext);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    internal static extern int D3DCompile(
        byte[] source, nuint length, string? sourceName, nint defines, nint include,
        string entry, string target, uint flags, uint flags2, out nint code, out nint errors);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool GetWindowDisplayAffinity(nint hwnd, out uint affinity);

    [DllImport("user32.dll")]
    internal static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    internal static extern bool GetWindowRect(nint hwnd, out NativeRect rect);

    static nint Vtbl(nint obj, int slot) => Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);

    delegate int QueryInterfaceFn(nint self, ref Guid iid, out nint result);
    delegate uint ReleaseFn(nint self);
    delegate nint BlobPtrFn(nint self);
    delegate nuint BlobSizeFn(nint self);

    internal static int QueryInterface(nint obj, Guid iid, out nint result) =>
        Marshal.GetDelegateForFunctionPointer<QueryInterfaceFn>(Vtbl(obj, 0))(obj, ref iid, out result);

    internal static void SafeRelease(ref nint obj)
    {
        if (obj == 0) return;
        nint tmp = obj;
        obj = 0;
        Marshal.GetDelegateForFunctionPointer<ReleaseFn>(Vtbl(tmp, 2))(tmp);
    }

    internal static byte[] ReadBlob(nint blob)
    {
        nint ptr = Marshal.GetDelegateForFunctionPointer<BlobPtrFn>(Vtbl(blob, 3))(blob);
        nuint size = Marshal.GetDelegateForFunctionPointer<BlobSizeFn>(Vtbl(blob, 4))(blob);
        var bytes = new byte[checked((int)size)];
        if (bytes.Length > 0) Marshal.Copy(ptr, bytes, 0, bytes.Length);
        return bytes;
    }

    internal static byte[] CompileShader(string hlsl, string entry, string target, out string? error)
    {
        nint code = 0, messages = 0;
        try
        {
            var src = Encoding.ASCII.GetBytes(hlsl);
            int hr = D3DCompile(src, (nuint)src.Length, null, 0, 0, entry, target, 0, 0, out code, out messages);
            if (hr < 0)
            {
                error = messages == 0 ? $"D3DCompile {entry} ({target}) 0x{hr:X8}" : Encoding.UTF8.GetString(ReadBlob(messages)).TrimEnd('\0');
                return [];
            }
            error = null;
            return ReadBlob(code);
        }
        finally
        {
            SafeRelease(ref messages);
            SafeRelease(ref code);
        }
    }

    // --- DXGI wrappers ---
    delegate int GetAdapterFn(nint dxgiDevice, out nint adapter);
    delegate int GetParentFn(nint obj, ref Guid iid, out nint parent);
    delegate int EnumOutputsFn(nint adapter, uint index, out nint output);
    delegate int GetOutputDescFn(nint output, out OutputDesc desc);
    delegate int DuplicateOutputFn(nint output1, nint device, out nint duplication);
    delegate int AcquireNextFrameFn(nint duplication, uint timeoutMs, out OutduplFrameInfo info, out nint resource);
    delegate int ReleaseFrameFn(nint duplication);
    delegate int CreateSwapChainForCompFn(nint factory2, nint device, ref SwapChainDesc1 desc, nint restrictOutput, out nint swapChain);
    delegate int PresentFn(nint swapChain, uint syncInterval, uint flags);
    delegate int GetBufferFn(nint swapChain, uint buffer, ref Guid iid, out nint surface);
    delegate int ResizeBuffersFn(nint swapChain, uint count, uint width, uint height, uint format, uint flags);

    internal static int DxgiDeviceGetAdapter(nint dxgiDevice, out nint adapter) =>
        Marshal.GetDelegateForFunctionPointer<GetAdapterFn>(Vtbl(dxgiDevice, 7))(dxgiDevice, out adapter);

    internal static int DxgiObjectGetParent(nint obj, Guid iid, out nint parent) =>
        Marshal.GetDelegateForFunctionPointer<GetParentFn>(Vtbl(obj, 6))(obj, ref iid, out parent);

    internal static int DxgiAdapterEnumOutputs(nint adapter, uint index, out nint output) =>
        Marshal.GetDelegateForFunctionPointer<EnumOutputsFn>(Vtbl(adapter, 7))(adapter, index, out output);

    internal static int DxgiOutputGetDesc(nint output, out OutputDesc desc) =>
        Marshal.GetDelegateForFunctionPointer<GetOutputDescFn>(Vtbl(output, 7))(output, out desc);

    internal static int DxgiOutput1DuplicateOutput(nint output1, nint device, out nint duplication) =>
        Marshal.GetDelegateForFunctionPointer<DuplicateOutputFn>(Vtbl(output1, 22))(output1, device, out duplication);

    internal static int DxgiDupAcquireNextFrame(nint duplication, uint timeoutMs, out OutduplFrameInfo info, out nint resource) =>
        Marshal.GetDelegateForFunctionPointer<AcquireNextFrameFn>(Vtbl(duplication, 8))(duplication, timeoutMs, out info, out resource);

    internal static int DxgiDupReleaseFrame(nint duplication) =>
        Marshal.GetDelegateForFunctionPointer<ReleaseFrameFn>(Vtbl(duplication, 14))(duplication);

    internal static int DxgiFactory2CreateSwapChainForComposition(nint factory2, nint device, ref SwapChainDesc1 desc, out nint swapChain) =>
        Marshal.GetDelegateForFunctionPointer<CreateSwapChainForCompFn>(Vtbl(factory2, 24))(factory2, device, ref desc, 0, out swapChain);

    internal static int DxgiSwapChainPresent(nint swapChain, uint syncInterval, uint flags) =>
        Marshal.GetDelegateForFunctionPointer<PresentFn>(Vtbl(swapChain, 8))(swapChain, syncInterval, flags);

    internal static int DxgiSwapChainGetBuffer(nint swapChain, uint buffer, Guid iid, out nint surface) =>
        Marshal.GetDelegateForFunctionPointer<GetBufferFn>(Vtbl(swapChain, 9))(swapChain, buffer, ref iid, out surface);

    internal static int DxgiSwapChainResizeBuffers(nint swapChain, uint count, uint width, uint height, uint format, uint flags) =>
        Marshal.GetDelegateForFunctionPointer<ResizeBuffersFn>(Vtbl(swapChain, 13))(swapChain, count, width, height, format, flags);

    // --- D3D11Device wrappers ---
    delegate int CreateBufferFn(nint device, ref BufferDesc desc, nint initData, out nint buffer);
    delegate int CreateTexture2DFn(nint device, ref Texture2DDesc desc, nint initData, out nint texture);
    delegate int CreateSrvFn(nint device, nint resource, nint desc, out nint srv);
    delegate int CreateRtvFn(nint device, nint resource, nint desc, out nint rtv);
    delegate int CreateShaderFn(nint device, byte[] bytecode, nuint length, nint linkage, out nint shader);
    delegate int CreateQueryFn(nint device, ref QueryDesc desc, out nint query);
    delegate int CreateSamplerFn(nint device, ref SamplerDesc desc, out nint sampler);
    delegate void GetTex2DDescFn(nint tex, out Texture2DDesc desc);

    internal static int DeviceCreateBuffer(nint device, ref BufferDesc desc, out nint buffer) =>
        Marshal.GetDelegateForFunctionPointer<CreateBufferFn>(Vtbl(device, 3))(device, ref desc, 0, out buffer);

    internal static int DeviceCreateTexture2D(nint device, ref Texture2DDesc desc, nint initData, out nint texture) =>
        Marshal.GetDelegateForFunctionPointer<CreateTexture2DFn>(Vtbl(device, 5))(device, ref desc, initData, out texture);

    internal static int DeviceCreateTexture2D(nint device, ref Texture2DDesc desc, byte[]? initialData, uint rowPitch, out nint texture)
    {
        if (initialData == null) return DeviceCreateTexture2D(device, ref desc, 0, out texture);
        var pin = GCHandle.Alloc(initialData, GCHandleType.Pinned);
        var data = new SubresourceData { SysMem = pin.AddrOfPinnedObject(), SysMemPitch = rowPitch, SysMemSlicePitch = 0 };
        var dataPtr = Marshal.AllocHGlobal(Marshal.SizeOf<SubresourceData>());
        try
        {
            Marshal.StructureToPtr(data, dataPtr, false);
            return DeviceCreateTexture2D(device, ref desc, dataPtr, out texture);
        }
        finally
        {
            Marshal.FreeHGlobal(dataPtr);
            pin.Free();
        }
    }

    internal static int DeviceCreateSrv(nint device, nint resource, out nint srv) =>
        Marshal.GetDelegateForFunctionPointer<CreateSrvFn>(Vtbl(device, 7))(device, resource, 0, out srv);

    internal static int DeviceCreateRtv(nint device, nint resource, out nint rtv) =>
        Marshal.GetDelegateForFunctionPointer<CreateRtvFn>(Vtbl(device, 9))(device, resource, 0, out rtv);

    internal static int DeviceCreateVertexShader(nint device, byte[] bytecode, out nint vs) =>
        Marshal.GetDelegateForFunctionPointer<CreateShaderFn>(Vtbl(device, 12))(device, bytecode, (nuint)bytecode.Length, 0, out vs);

    internal static int DeviceCreatePixelShader(nint device, byte[] bytecode, out nint ps) =>
        Marshal.GetDelegateForFunctionPointer<CreateShaderFn>(Vtbl(device, 15))(device, bytecode, (nuint)bytecode.Length, 0, out ps);

    internal static int DeviceCreateSampler(nint device, ref SamplerDesc desc, out nint sampler) =>
        Marshal.GetDelegateForFunctionPointer<CreateSamplerFn>(Vtbl(device, 23))(device, ref desc, out sampler);

    internal static int DeviceCreateOcclusionQuery(nint device, out nint query)
    {
        var desc=new QueryDesc{Query=D3D11_QUERY_OCCLUSION};
        return Marshal.GetDelegateForFunctionPointer<CreateQueryFn>(Vtbl(device,24))(device,ref desc,out query);
    }

    internal static void Texture2DGetDesc(nint texture, out Texture2DDesc desc) =>
        Marshal.GetDelegateForFunctionPointer<GetTex2DDescFn>(Vtbl(texture, 10))(texture, out desc);

    // --- D3D11DeviceContext wrappers ---
    delegate void SetObjectsFn(nint ctx, uint start, uint count, nint[] objects);
    delegate void SetShaderFn(nint ctx, nint shader, nint instances, uint count);
    delegate void DrawFn(nint ctx, uint vertexCount, uint startVertex);
    delegate int MapFn(nint ctx, nint resource, uint subresource, uint mapType, uint mapFlags, out MappedSubresource mapped);
    delegate void UnmapFn(nint ctx, nint resource, uint subresource);
    delegate void SetInputLayoutFn(nint ctx, nint layout);
    delegate void SetTopologyFn(nint ctx, uint topology);
    delegate void SetRenderTargetsFn(nint ctx, uint count, nint[] rtvs, nint dsv);
    delegate void SetViewportsFn(nint ctx, uint count, ref Viewport viewport);
    delegate void CopySubresourceRegionFn(nint ctx, nint dst, uint dstSub, uint dstX, uint dstY, uint dstZ, nint src, uint srcSub, ref Box box);
    delegate void CopyResourceFn(nint ctx, nint dst, nint src);
    delegate void UpdateSubresourceFn(nint ctx, nint dst, uint dstSub, nint dstBox, nint srcData, uint srcRowPitch, uint srcDepthPitch);
    delegate void QueryOpFn(nint ctx,nint query);
    delegate int QueryDataFn(nint ctx,nint query,out ulong value,uint size,uint flags);
    delegate void FlushFn(nint ctx);
    delegate void ClearRtvFn(nint ctx, nint rtv, float[] color);

    internal static void ContextPsSetShaderResources(nint ctx, nint srv)
    {
        nint[] arr = [srv];
        Marshal.GetDelegateForFunctionPointer<SetObjectsFn>(Vtbl(ctx, 8))(ctx, 0, 1, arr);
    }

    internal static void ContextPsSetTwoShaderResources(nint ctx,nint first,nint second)
    {
        nint[] arr=[first,second];
        Marshal.GetDelegateForFunctionPointer<SetObjectsFn>(Vtbl(ctx,8))(ctx,0,2,arr);
    }
    internal static void ContextBeginQuery(nint ctx,nint query)=>
        Marshal.GetDelegateForFunctionPointer<QueryOpFn>(Vtbl(ctx,27))(ctx,query);
    internal static void ContextEndQuery(nint ctx,nint query)=>
        Marshal.GetDelegateForFunctionPointer<QueryOpFn>(Vtbl(ctx,28))(ctx,query);
    internal static int ContextReadOcclusionQuery(nint ctx,nint query,out ulong samples)=>
        Marshal.GetDelegateForFunctionPointer<QueryDataFn>(Vtbl(ctx,29))(ctx,query,out samples,8,D3D11_ASYNC_GETDATA_DONOTFLUSH);
    internal static void ContextFlush(nint ctx)=>
        Marshal.GetDelegateForFunctionPointer<FlushFn>(Vtbl(ctx,111))(ctx);
    internal static void ContextPsSetShader(nint ctx, nint ps) =>
        Marshal.GetDelegateForFunctionPointer<SetShaderFn>(Vtbl(ctx, 9))(ctx, ps, 0, 0);

    internal static void ContextPsSetSamplers(nint ctx, nint sampler)
    {
        nint[] arr = [sampler];
        Marshal.GetDelegateForFunctionPointer<SetObjectsFn>(Vtbl(ctx, 10))(ctx, 0, 1, arr);
    }

    internal static void ContextVsSetShader(nint ctx, nint vs) =>
        Marshal.GetDelegateForFunctionPointer<SetShaderFn>(Vtbl(ctx, 11))(ctx, vs, 0, 0);

    internal static void ContextDraw(nint ctx, uint vertexCount, uint startVertex = 0) =>
        Marshal.GetDelegateForFunctionPointer<DrawFn>(Vtbl(ctx, 13))(ctx, vertexCount, startVertex);

    internal static int ContextMap(nint ctx, nint resource, uint mapType, out MappedSubresource mapped,uint flags=0) =>
        Marshal.GetDelegateForFunctionPointer<MapFn>(Vtbl(ctx, 14))(ctx, resource, 0, mapType, flags, out mapped);

    internal static void ContextUnmap(nint ctx, nint resource) =>
        Marshal.GetDelegateForFunctionPointer<UnmapFn>(Vtbl(ctx, 15))(ctx, resource, 0);

    internal static void ContextPsSetConstantBuffer(nint ctx, nint cb)
    {
        nint[] arr = [cb];
        Marshal.GetDelegateForFunctionPointer<SetObjectsFn>(Vtbl(ctx, 16))(ctx, 0, 1, arr);
    }

    internal static void ContextIaSetInputLayout(nint ctx, nint layout) =>
        Marshal.GetDelegateForFunctionPointer<SetInputLayoutFn>(Vtbl(ctx, 17))(ctx, layout);

    internal static void ContextIaSetTopology(nint ctx, uint topology) =>
        Marshal.GetDelegateForFunctionPointer<SetTopologyFn>(Vtbl(ctx, 24))(ctx, topology);

    internal static void ContextOmSetRenderTarget(nint ctx, nint rtv)
    {
        nint[] arr = [rtv];
        Marshal.GetDelegateForFunctionPointer<SetRenderTargetsFn>(Vtbl(ctx, 33))(ctx, 1, arr, 0);
    }

    internal static void ContextRsSetViewport(nint ctx, float width, float height)
    {
        var vp = new Viewport { TopLeftX = 0, TopLeftY = 0, Width = width, Height = height, MinDepth = 0, MaxDepth = 1 };
        Marshal.GetDelegateForFunctionPointer<SetViewportsFn>(Vtbl(ctx, 44))(ctx, 1, ref vp);
    }

    internal static void ContextCopySubresourceRegion(nint ctx, nint dst, uint dstX, uint dstY, nint src, ref Box srcBox) =>
        Marshal.GetDelegateForFunctionPointer<CopySubresourceRegionFn>(Vtbl(ctx, 46))(ctx, dst, 0, dstX, dstY, 0, src, 0, ref srcBox);

    internal static void ContextCopyResource(nint ctx, nint dst, nint src) =>
        Marshal.GetDelegateForFunctionPointer<CopyResourceFn>(Vtbl(ctx, 47))(ctx, dst, src);

    internal static void ContextUpdateConstantBuffer<T>(nint ctx, nint cb, ref T value) where T : struct
    {
        var size = Marshal.SizeOf<T>();
        var mem = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(value, mem, false);
            Marshal.GetDelegateForFunctionPointer<UpdateSubresourceFn>(Vtbl(ctx, 48))(ctx, cb, 0, 0, mem, 0, 0);
        }
        finally { Marshal.FreeHGlobal(mem); }
    }

    internal static void ContextClearRtv(nint ctx, nint rtv, float r = 0, float g = 0, float b = 0, float a = 0)
    {
        float[] color = [r, g, b, a];
        Marshal.GetDelegateForFunctionPointer<ClearRtvFn>(Vtbl(ctx, 50))(ctx, rtv, color);
    }
}

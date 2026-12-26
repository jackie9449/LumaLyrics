using System.Runtime.InteropServices;
using ABI.Windows.Graphics.Effects;
using LumaLyrics.Infrastructure;
using Windows.Graphics.Effects;
using Windows.UI.Composition;
using WinRT;

namespace LumaLyrics.App;

internal readonly record struct BackdropEffectParameters(float BlurAmount, float Saturation);

internal static class CompositionBackdropEffects
{
    const string BlurPath = "Blur.StandardDeviation", SaturationPath = "Sat.Saturation";

    internal static BackdropEffectParameters ComputeParameters(OverlayAppearance appearance)
    {
        float intensity = (float)Math.Clamp(appearance.GlassIntensity, 0, 1);
        return appearance.Material == "frost"
            ? new(18f + 12f * intensity, 1.04f + .08f * intensity)
            : new(4f + 4.5f * intensity, 1.15f + .25f * intensity);
    }

    internal static bool TryCreateBrush(Compositor compositor, CompositionBackdropBrush hostBackdrop,
        BackdropEffectParameters initial, out CompositionEffectFactory? factory,
        out CompositionEffectBrush? brush, out string? error)
    {
        factory = null;
        brush = null;
        error = null;
        try
        {
            var blur = new Node("Blur", new("1feb6d69-2fe6-4ac9-8c58-1d7f93e7a6a5"),
                "StandardDeviation", [initial.BlurAmount, 1u, 1u], new CompositionEffectSourceParameter("backdrop"));
            var root = new Node("Sat", new("5cb2d9cf-327d-459f-a0ce-40c0b2086bf7"),
                "Saturation", [initial.Saturation], blur);
            factory = compositor.CreateEffectFactory(root, [BlurPath, SaturationPath]);
            if (factory.LoadStatus is not (CompositionEffectFactoryLoadStatus.Success or CompositionEffectFactoryLoadStatus.Pending))
                throw factory.ExtendedError ?? new InvalidOperationException(factory.LoadStatus.ToString());
            brush = factory.CreateBrush();
            brush.SetSourceParameter("backdrop", hostBackdrop);
            ApplyParameters(brush, initial);
            return true;
        }
        catch (Exception ex)
        {
            error = $"0x{ex.HResult:X8} {ex.Message}";
            brush?.Dispose();
            factory?.Dispose();
            brush = null;
            factory = null;
            return false;
        }
    }

    internal static void ApplyParameters(CompositionEffectBrush brush, BackdropEffectParameters parameters)
    {
        var properties = brush.Properties;
        properties.InsertScalar(BlurPath, parameters.BlurAmount);
        properties.InsertScalar(SaturationPath, parameters.Saturation);
    }

    // CsWinRT owns identity, IInspectable, reference counting and both projected interfaces.
    // The D2D extension alone derives directly from IUnknown and uses a native ABI.
    [WinRTExposedType(typeof(EffectInterfaces))]
    sealed class Node(string name, Guid id, string property, object[] values, IGraphicsEffectSource source)
        : IGraphicsEffect, IGraphicsEffectSource
    {
        public string Name { get; set; } = name;
        internal readonly Guid Id = id;
        internal readonly string Property = property;
        internal readonly object[] Values = values;
        internal readonly IGraphicsEffectSource Source = source;
    }

    sealed class EffectInterfaces : IWinRTExposedTypeDetails
    {
        const int InvalidArgument = unchecked((int)0x80070057);
        static readonly Guid PropertyValueId = new("4bd682dd-7554-40e9-9a9b-82654ede7e62");
        delegate int EffectId(nint self, out Guid id);
        delegate int Mapping(nint self, nint name, out uint index, out uint mapping);
        delegate int Count(nint self, out uint count);
        delegate int Item(nint self, uint index, out nint item);

        // Root the reverse P/Invoke delegates for the lifetime of the shared vtable.
        static readonly Delegate[] Methods = [
            new EffectId(GetEffectId), new Mapping(GetNamedPropertyMapping), new Count(GetPropertyCount),
            new Item(GetProperty), new Item(GetSource), new Count(GetSourceCount)];
        static readonly nint Vtable = BuildVtable();

        public ComWrappers.ComInterfaceEntry[] GetExposedInterfaces() =>
        [
            new() { IID = IGraphicsEffectMethods.IID, Vtable = IGraphicsEffectMethods.AbiToProjectionVftablePtr },
            new() { IID = IGraphicsEffectSourceMethods.IID, Vtable = IGraphicsEffectSourceMethods.AbiToProjectionVftablePtr },
            new() { IID = new("2fc57384-a068-44d7-a331-30982fcf7177"), Vtable = Vtable }
        ];

        static nint BuildVtable()
        {
            var table = ComWrappersSupport.AllocateVtableMemory(typeof(Node), (3 + Methods.Length) * IntPtr.Size);
            for (int i = 0; i < 3; i++)
                Marshal.WriteIntPtr(table, i * IntPtr.Size, Marshal.ReadIntPtr(ComWrappersSupport.IUnknownVftblPtr, i * IntPtr.Size));
            for (int i = 0; i < Methods.Length; i++)
                Marshal.WriteIntPtr(table, (3 + i) * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(Methods[i]));
            return table;
        }

        static int GetEffectId(nint self, out Guid id)
        {
            id = ComWrappersSupport.FindObject<Node>(self).Id;
            return 0;
        }

        static int GetNamedPropertyMapping(nint self, nint name, out uint index, out uint mapping)
        {
            index = mapping = 0;
            try
            {
                if (Marshal.PtrToStringUni(name) != ComWrappersSupport.FindObject<Node>(self).Property)
                    return InvalidArgument;
                mapping = 1; // GRAPHICS_EFFECT_PROPERTY_MAPPING_DIRECT
                return 0;
            }
            catch (Exception ex) { return ex.HResult; }
        }

        static int GetPropertyCount(nint self, out uint count)
        {
            count = (uint)ComWrappersSupport.FindObject<Node>(self).Values.Length;
            return 0;
        }

        static int GetProperty(nint self, uint index, out nint item)
        {
            item = 0;
            try
            {
                var values = ComWrappersSupport.FindObject<Node>(self).Values;
                if (index >= values.Length) return InvalidArgument;
                // CsWinRT boxes Single/UInt32. Return an owned IPropertyValue, not IInspectable.
                using var boxed = MarshalInspectable<object>.CreateMarshaler(values[index]);
                return boxed.TryAs(PropertyValueId, out item);
            }
            catch (Exception ex) { return ex.HResult; }
        }

        static int GetSource(nint self, uint index, out nint item)
        {
            item = 0;
            if (index != 0) return InvalidArgument;
            try
            {
                item = MarshalInterface<IGraphicsEffectSource>.FromManaged(ComWrappersSupport.FindObject<Node>(self).Source);
                return 0;
            }
            catch (Exception ex) { return ex.HResult; }
        }

        static int GetSourceCount(nint self, out uint count)
        {
            count = 1;
            return 0;
        }
    }
}

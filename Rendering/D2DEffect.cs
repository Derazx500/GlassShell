using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Graphics.Effects;
using WinRT;

namespace GlassShell.Rendering;

/// <summary>
/// A built-in Direct2D effect described by CLSID + property values, consumable by Windows.UI.Composition.
/// Replaces Win2D's effect classes (Win2D would pull in the Windows App SDK runtime and blow the RAM budget).
/// Composition reads the effect through the classic COM interface IGraphicsEffectD2D1Interop,
/// which we hand out from ICustomQueryInterface with a hand-built vtable.
/// </summary>
[GeneratedWinRTExposedType] // CsWinRT emits the IGraphicsEffect CCW vtable (works under trimming/AOT)
internal sealed unsafe partial class D2DEffect : IGraphicsEffect, ICustomQueryInterface
{
    private static readonly Guid IID_GraphicsEffectD2D1Interop = new("2FC57384-A068-44D7-A331-30982FCF7177");
    private static readonly Guid IID_IPropertyValue = new("4BD682DD-7554-40E9-9A9B-82654EDE7E62");
    private static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
    private const int S_OK = 0, E_INVALIDARG = unchecked((int)0x80070057), E_FAIL = unchecked((int)0x80004005);

    private static readonly void** Vtbl = CreateVtbl();

    private readonly Guid _clsid;
    private readonly IGraphicsEffectSource[] _sources;
    private readonly object[] _props; // float, uint, bool or float[] (vectors/matrices), in D2D property-index order
    private readonly Dictionary<string, uint> _animatable = [];
    private Block* _block;

    public D2DEffect(Guid clsid, IGraphicsEffectSource[] sources, params object[] props)
    {
        _clsid = clsid;
        _sources = sources;
        _props = props;
    }

    public string Name { get; set; } = "";

    /// <summary>Exposes property <paramref name="index"/> as "Name.<paramref name="property"/>" for brush.Properties / animations.</summary>
    public D2DEffect Animatable(string property, uint index)
    {
        _animatable[property] = index;
        return this;
    }

    private struct Block
    {
        public void** Vtbl;
        public nint Identity; // the CCW's IUnknown: AddRef/Release/QI forward there so COM identity and lifetime stay unified
        public nint Handle;
    }

    CustomQueryInterfaceResult ICustomQueryInterface.GetInterface(ref Guid iid, out nint ppv)
    {
        ppv = 0;
        if (iid != IID_GraphicsEffectD2D1Interop) return CustomQueryInterfaceResult.NotHandled;
        if (_block == null)
        {
            nint inspectable = MarshalInspectable<object>.FromManaged(this);
            Marshal.QueryInterface(inspectable, in IID_IUnknown, out nint identity);
            Marshal.Release(inspectable);
            Marshal.Release(identity); // CCW is cached by ComWrappers for the object's lifetime; the strong handle below keeps both alive
            _block = (Block*)NativeMemory.Alloc((nuint)sizeof(Block));
            *_block = new Block { Vtbl = Vtbl, Identity = identity, Handle = GCHandle.ToIntPtr(GCHandle.Alloc(this)) };
        }
        Marshal.AddRef(_block->Identity);
        ppv = (nint)_block;
        return CustomQueryInterfaceResult.Handled;
    }

    private static D2DEffect Self(Block* b) => (D2DEffect)GCHandle.FromIntPtr(b->Handle).Target!;

    private static void** CreateVtbl()
    {
        var v = (void**)NativeMemory.Alloc(9, (nuint)sizeof(void*));
        v[0] = (delegate* unmanaged[Stdcall]<Block*, Guid*, nint*, int>)&QueryInterface;
        v[1] = (delegate* unmanaged[Stdcall]<Block*, uint>)&AddRef;
        v[2] = (delegate* unmanaged[Stdcall]<Block*, uint>)&Release;
        v[3] = (delegate* unmanaged[Stdcall]<Block*, Guid*, int>)&GetEffectId;
        v[4] = (delegate* unmanaged[Stdcall]<Block*, char*, uint*, int*, int>)&GetNamedPropertyMapping;
        v[5] = (delegate* unmanaged[Stdcall]<Block*, uint*, int>)&GetPropertyCount;
        v[6] = (delegate* unmanaged[Stdcall]<Block*, uint, nint*, int>)&GetProperty;
        v[7] = (delegate* unmanaged[Stdcall]<Block*, uint, nint*, int>)&GetSource;
        v[8] = (delegate* unmanaged[Stdcall]<Block*, uint*, int>)&GetSourceCount;
        return v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(Block* b, Guid* iid, nint* ppv)
    {
        if (*iid == IID_GraphicsEffectD2D1Interop)
        {
            Marshal.AddRef(b->Identity);
            *ppv = (nint)b;
            return S_OK;
        }
        return Marshal.QueryInterface(b->Identity, in *iid, out *ppv);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(Block* b) => (uint)Marshal.AddRef(b->Identity);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(Block* b) => (uint)Marshal.Release(b->Identity);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetEffectId(Block* b, Guid* id)
    {
        *id = Self(b)._clsid;
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetNamedPropertyMapping(Block* b, char* name, uint* index, int* mapping)
    {
        if (!Self(b)._animatable.TryGetValue(new string(name), out uint i)) return E_INVALIDARG;
        *index = i;
        *mapping = 1; // GRAPHICS_EFFECT_PROPERTY_MAPPING_DIRECT
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetPropertyCount(Block* b, uint* count)
    {
        *count = (uint)Self(b)._props.Length;
        return S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetProperty(Block* b, uint index, nint* value)
    {
        *value = 0;
        try
        {
            var props = Self(b)._props;
            if (index >= props.Length) return E_INVALIDARG;
            // CsWinRT boxes float/uint/bool/float[] as IReference(Array)<T>, which implements IPropertyValue.
            nint inspectable = MarshalInspectable<object>.FromManaged(props[index]);
            int hr = Marshal.QueryInterface(inspectable, in IID_IPropertyValue, out *value);
            Marshal.Release(inspectable);
            return hr;
        }
        catch (Exception e) { return e.HResult != 0 ? e.HResult : E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetSource(Block* b, uint index, nint* source)
    {
        *source = 0;
        try
        {
            var sources = Self(b)._sources;
            if (index >= sources.Length) return E_INVALIDARG;
            *source = MarshalInterface<IGraphicsEffectSource>.FromManaged(sources[index]);
            return S_OK;
        }
        catch (Exception e) { return e.HResult != 0 ? e.HResult : E_FAIL; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetSourceCount(Block* b, uint* count)
    {
        *count = (uint)Self(b)._sources.Length;
        return S_OK;
    }
}

/// <summary>CLSIDs of the D2D built-in effects that Windows.UI.Composition can compile.</summary>
internal static class D2DClsid
{
    public static readonly Guid GaussianBlur = new("1FEB6D69-2FE6-4AC9-8C58-1D7F93E7A6A5");
    public static readonly Guid ColorMatrix = new("921F03D6-641C-47DF-852D-B4BB6153AE11");
    public static readonly Guid AffineTransform2D = new("6AA97485-6354-4CFC-908C-E4A74F62C96C");
    public static readonly Guid Blend = new("81C5B77B-13F8-4CDD-AD20-C890547AC65D");
    public static readonly Guid Border = new("2A2D49C0-4ACF-43C7-8C6A-7C4A27874D27");
}

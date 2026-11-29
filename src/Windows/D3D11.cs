using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace VL.Skia.Renderer.CrossPlatform.Windows;

/// <summary>
/// The few Direct3D 11 / DXGI calls of the Windows readback (<see cref="D3D11Readback"/>), as raw COM calls through the
/// vtables: no Vortice or other wrapper (and its dependencies) in the package. All blittable: a call allocates nothing.
/// Pointers are COM interface pointers with one reference owned by whoever holds them (<see cref="Release"/>).
/// </summary>
[SupportedOSPlatform("windows6.1")]
internal static unsafe class D3D11
{
    public const uint FORMAT_R8G8B8A8_UNORM = 28, FORMAT_B8G8R8A8_UNORM = 87;
    public const uint USAGE_DEFAULT = 0, USAGE_STAGING = 3;
    public const uint BIND_SHADER_RESOURCE = 0x8, BIND_RENDER_TARGET = 0x20;
    public const uint CPU_ACCESS_READ = 0x20000;
    public const uint MISC_SHARED_KEYEDMUTEX = 0x100;
    public const uint MAP_READ = 1;
    const uint SDK_VERSION = 7, CREATE_DEVICE_BGRA_SUPPORT = 0x20, FEATURE_LEVEL_11_0 = 0xb000, DRIVER_TYPE_UNKNOWN = 0;

    static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    static readonly Guid IID_IDXGIResource = new("035f3ab4-482e-4e50-b41f-8a7f8bd8960b");
    static readonly Guid IID_IDXGIKeyedMutex = new("9d8e1289-d7b3-465f-8126-250e349af85d");
    static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [StructLayout(LayoutKind.Sequential)]
    public struct Texture2DDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MappedSubresource
    {
        public void* Data;
        public uint RowPitch, DepthPitch;
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    static extern int D3D11CreateDevice(IntPtr adapter, uint driverType, IntPtr software, uint flags, uint* featureLevels,
        uint featureLevelCount, uint sdkVersion, IntPtr* device, uint* featureLevel, IntPtr* immediateContext);

    static void** VTable(IntPtr self) => *(void***)self;

    static void Check(int hr, string what)
    {
        if (hr < 0)
            throw new COMException($"{what} failed (0x{hr:X8})", hr);
    }

    public static uint AddRef(IntPtr self) => ((delegate* unmanaged<IntPtr, uint>)VTable(self)[1])(self);

    public static void Release(ref IntPtr self)
    {
        var p = self;
        self = IntPtr.Zero;
        if (p != IntPtr.Zero)
            ((delegate* unmanaged<IntPtr, uint>)VTable(p)[2])(p);
    }

    static IntPtr QueryInterface(IntPtr self, in Guid iid, string what)
    {
        IntPtr result;
        fixed (Guid* g = &iid)
            Check(((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)VTable(self)[0])(self, g, &result), what);
        return result;
    }

    /// <summary>A device of its own on the adapter of <paramref name="device"/> (the GPU VL.Skia draws with), and its
    /// immediate context, for the readback thread.</summary>
    public static (IntPtr Device, IntPtr Context) CreateDeviceOnAdapterOf(IntPtr device)
    {
        var dxgiDevice = QueryInterface(device, IID_IDXGIDevice, "IDXGIDevice");
        IntPtr adapter;
        try
        {
            // IDXGIDevice::GetAdapter (IDXGIObject: 3-6)
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)VTable(dxgiDevice)[7])(dxgiDevice, &adapter), "IDXGIDevice::GetAdapter");
        }
        finally
        {
            Release(ref dxgiDevice);
        }
        try
        {
            IntPtr newDevice, context;
            uint level = FEATURE_LEVEL_11_0, got;
            Check(D3D11CreateDevice(adapter, DRIVER_TYPE_UNKNOWN, IntPtr.Zero, CREATE_DEVICE_BGRA_SUPPORT, &level, 1,
                SDK_VERSION, &newDevice, &got, &context), "D3D11CreateDevice");
            return (newDevice, context);
        }
        finally
        {
            Release(ref adapter);
        }
    }

    /// <summary>ID3D11Device::CreateTexture2D (5).</summary>
    public static IntPtr CreateTexture2D(IntPtr device, in Texture2DDesc desc)
    {
        IntPtr texture;
        fixed (Texture2DDesc* d = &desc)
            Check(((delegate* unmanaged<IntPtr, Texture2DDesc*, void*, IntPtr*, int>)VTable(device)[5])(device, d, null, &texture), "CreateTexture2D");
        return texture;
    }

    /// <summary>ID3D11Device::OpenSharedResource (28), as an ID3D11Texture2D.</summary>
    public static IntPtr OpenSharedTexture(IntPtr device, IntPtr handle)
    {
        IntPtr texture;
        var iid = IID_ID3D11Texture2D;
        Check(((delegate* unmanaged<IntPtr, IntPtr, Guid*, IntPtr*, int>)VTable(device)[28])(device, handle, &iid, &texture), "OpenSharedResource");
        return texture;
    }

    /// <summary>ID3D11Texture2D::GetDesc (10: IUnknown 0-2, ID3D11DeviceChild 3-6, ID3D11Resource 7-9).</summary>
    public static Texture2DDesc GetDesc(IntPtr texture)
    {
        Texture2DDesc desc;
        ((delegate* unmanaged<IntPtr, Texture2DDesc*, void>)VTable(texture)[10])(texture, &desc);
        return desc;
    }

    /// <summary>IDXGIResource::GetSharedHandle (8): the legacy shared handle of a texture made with a shared flag.</summary>
    public static IntPtr GetSharedHandle(IntPtr texture)
    {
        var resource = QueryInterface(texture, IID_IDXGIResource, "IDXGIResource");
        try
        {
            IntPtr handle;
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)VTable(resource)[8])(resource, &handle), "GetSharedHandle");
            return handle;
        }
        finally
        {
            Release(ref resource);
        }
    }

    public static IntPtr KeyedMutex(IntPtr texture) => QueryInterface(texture, IID_IDXGIKeyedMutex, "IDXGIKeyedMutex");

    /// <summary>IDXGIKeyedMutex::AcquireSync (8). True: acquired; false: time-out or abandoned.</summary>
    public static bool AcquireSync(IntPtr mutex, ulong key, uint milliseconds)
        => ((delegate* unmanaged<IntPtr, ulong, uint, int>)VTable(mutex)[8])(mutex, key, milliseconds) == 0;

    /// <summary>IDXGIKeyedMutex::ReleaseSync (9).</summary>
    public static bool ReleaseSync(IntPtr mutex, ulong key)
        => ((delegate* unmanaged<IntPtr, ulong, int>)VTable(mutex)[9])(mutex, key) >= 0;

    /// <summary>ID3D11DeviceContext::CopyResource (47).</summary>
    public static void CopyResource(IntPtr context, IntPtr destination, IntPtr source)
        => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)VTable(context)[47])(context, destination, source);

    /// <summary>ID3D11DeviceContext::Map (14).</summary>
    public static bool Map(IntPtr context, IntPtr resource, out MappedSubresource mapped)
    {
        MappedSubresource m;
        var hr = ((delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, MappedSubresource*, int>)VTable(context)[14])(context, resource, 0, MAP_READ, 0, &m);
        mapped = m;
        return hr >= 0;
    }

    /// <summary>ID3D11DeviceContext::Unmap (15).</summary>
    public static void Unmap(IntPtr context, IntPtr resource)
        => ((delegate* unmanaged<IntPtr, IntPtr, uint, void>)VTable(context)[15])(context, resource, 0);
}

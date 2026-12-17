using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace MirrorHub.App.Recording;

/// <summary>
/// The COM/WinRT glue needed to drive Windows.Graphics.Capture from a WPF app:
/// creating a capture item for an HWND, and converting between Direct3D 11
/// objects and their WinRT (<c>IDirect3DDevice</c> / <c>IDirect3DSurface</c>)
/// wrappers. None of this is exposed by the C# projections.
/// </summary>
internal static class CaptureInterop
{
    private static readonly Guid GraphicsCaptureItemIid =
        new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);
        IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
    }

    [ComImport]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface([In] ref Guid iid);
    }

    // The activation factory is fetched through the Win32 WinRT entry points
    // rather than CsWinRT's helpers: those helpers' shape varies between
    // projection versions, while these exports do not.
    [DllImport("combase.dll", PreserveSig = false)]
    private static extern void WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = false)]
    private static extern void WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = false)]
    private static extern void RoGetActivationFactory(
        IntPtr activatableClassId, [In] ref Guid iid,
        [MarshalAs(UnmanagedType.IUnknown)] out object factory);

    [DllImport("d3d11.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern IntPtr CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice);

    [DllImport("d3d11.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern IntPtr CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface);

    /// <summary>Creates a capture item that tracks a single top-level window.</summary>
    public static GraphicsCaptureItem CreateItemForWindow(IntPtr hwnd)
    {
        const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
        var interopIid = typeof(IGraphicsCaptureItemInterop).GUID;

        WindowsCreateString(className, className.Length, out var classId);
        try
        {
            RoGetActivationFactory(classId, ref interopIid, out var factoryObject);
            var factory = (IGraphicsCaptureItemInterop)factoryObject;

            var iid = GraphicsCaptureItemIid;
            var itemPtr = factory.CreateForWindow(hwnd, ref iid);
            try
            {
                return GraphicsCaptureItem.FromAbi(itemPtr);
            }
            finally
            {
                Marshal.Release(itemPtr);
            }
        }
        finally
        {
            WindowsDeleteString(classId);
        }
    }

    /// <summary>Wraps a D3D11 device as the WinRT device the frame pool needs.</summary>
    public static IDirect3DDevice CreateRuntimeDevice(ID3D11Device device)
    {
        using var dxgiDevice = device.QueryInterface<IDXGIDevice>();
        var ptr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer);
        try
        {
            return MarshalInterface<IDirect3DDevice>.FromAbi(ptr);
        }
        finally
        {
            Marshal.Release(ptr);
        }
    }

    /// <summary>Wraps a texture as the WinRT surface a media sample needs.</summary>
    public static IDirect3DSurface CreateRuntimeSurface(ID3D11Texture2D texture)
    {
        using var dxgiSurface = texture.QueryInterface<IDXGISurface>();
        var ptr = CreateDirect3D11SurfaceFromDXGISurface(dxgiSurface.NativePointer);
        try
        {
            return MarshalInterface<IDirect3DSurface>.FromAbi(ptr);
        }
        finally
        {
            Marshal.Release(ptr);
        }
    }

    /// <summary>Unwraps a captured frame's surface back to a D3D11 texture.</summary>
    public static ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        var access = surface.As<IDirect3DDxgiInterfaceAccess>();
        var iid = typeof(ID3D11Texture2D).GUID;
        var ptr = access.GetInterface(ref iid);
        return new ID3D11Texture2D(ptr);
    }
}

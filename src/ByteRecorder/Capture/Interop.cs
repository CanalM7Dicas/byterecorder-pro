using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using Vortice.Direct3D11;
using WinRT;

namespace ByteRecorder.Capture;

internal static class Interop
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow(IntPtr window, [In] ref Guid iid);
        IntPtr CreateForMonitor(IntPtr monitor, [In] ref Guid iid);
    }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface([In] ref Guid iid);
    }

    [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", SetLastError = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr classId, [In] ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string src, int len, out IntPtr hstr);
    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstr);

    private static readonly Guid GraphicsCaptureItemGuid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid Texture2DGuid = new("6f15aaf2-c208-4e45-b25c-3c9ffa6d3b0c");

    public static GraphicsCaptureItem CreateItemForMonitor(IntPtr hmon) => CreateItem(hmon, true);
    public static GraphicsCaptureItem CreateItemForWindow(IntPtr hwnd) => CreateItem(hwnd, false);

    private static GraphicsCaptureItem CreateItem(IntPtr handle, bool monitor)
    {
        var factoryIid = typeof(IGraphicsCaptureItemInterop).GUID;
        const string cls = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(cls, cls.Length, out var hs));
        IntPtr fptr;
        try { Marshal.ThrowExceptionForHR(RoGetActivationFactory(hs, ref factoryIid, out fptr)); }
        finally { WindowsDeleteString(hs); }
        var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(fptr);
        var iid = GraphicsCaptureItemGuid;
        var ptr = monitor ? interop.CreateForMonitor(handle, ref iid) : interop.CreateForWindow(handle, ref iid);
        try { return MarshalInterface<GraphicsCaptureItem>.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    public static IDirect3DDevice CreateWinRTDevice(ID3D11Device device)
    {
        using var dxgi = device.QueryInterface<Vortice.DXGI.IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var ptr));
        try { return MarshalInterface<IDirect3DDevice>.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    public static unsafe ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        var unk = ((IWinRTObject)surface).NativeObject.ThisPtr; Marshal.AddRef(unk);
        try
        {
            var accessIid = typeof(IDirect3DDxgiInterfaceAccess).GUID;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unk, in accessIid, out var access));
            try
            {
                var iid = typeof(ID3D11Texture2D).GUID;
                var vtbl = *(IntPtr**)access;
                var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtbl[3];
                IntPtr ptr;
                Marshal.ThrowExceptionForHR(getInterface(access, &iid, &ptr));
                return new ID3D11Texture2D(ptr);
            }
            finally { Marshal.Release(access); }
        }
        finally { Marshal.Release(unk); }
    }
}

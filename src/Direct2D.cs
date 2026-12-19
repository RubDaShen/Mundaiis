using System;
using System.Runtime.InteropServices;

// Just enough Direct2D interop to draw bitmaps on a GPU render target bound to a window.
// Slots we never call are declared as placeholders so the vtable layout stays correct.
namespace Mundaiis
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_PIXEL_FORMAT { public int Format; public int AlphaMode; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_RENDER_TARGET_PROPERTIES
    {
        public int Type;
        public D2D_PIXEL_FORMAT PixelFormat;
        public float DpiX, DpiY;
        public int Usage;
        public int MinLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_SIZE_U
    {
        public uint Width, Height;
        public D2D_SIZE_U(int w, int h) { Width = (uint)w; Height = (uint)h; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_HWND_RENDER_TARGET_PROPERTIES
    {
        public IntPtr Hwnd;
        public D2D_SIZE_U PixelSize;
        public int PresentOptions;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_BITMAP_PROPERTIES
    {
        public D2D_PIXEL_FORMAT PixelFormat;
        public float DpiX, DpiY;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_RECT_F
    {
        public float Left, Top, Right, Bottom;
        public D2D_RECT_F(float l, float t, float r, float b) { Left = l; Top = t; Right = r; Bottom = b; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_RECT_U
    {
        public uint Left, Top, Right, Bottom;
        public D2D_RECT_U(uint l, uint t, uint r, uint b) { Left = l; Top = t; Right = r; Bottom = b; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_COLOR_F { public float R, G, B, A; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_POINT_2F
    {
        public float X, Y;
        public D2D_POINT_2F(float x, float y) { X = x; Y = y; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_ELLIPSE
    {
        public D2D_POINT_2F Point;
        public float RadiusX, RadiusY;
        public D2D_ELLIPSE(float x, float y, float radius) { Point = new D2D_POINT_2F(x, y); RadiusX = radius; RadiusY = radius; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_MATRIX_3X2_F { public float M11, M12, M21, M22, Dx, Dy; }

    /// What a layer does to everything drawn into it; here only Opacity is used, to fade a whole
    /// figure evenly (drawn part by part, its overlapping lines would show through each other).
    [StructLayout(LayoutKind.Sequential)]
    internal struct D2D_LAYER_PARAMETERS
    {
        public D2D_RECT_F ContentBounds;
        public IntPtr GeometricMask;
        public int MaskAntialiasMode;
        public D2D_MATRIX_3X2_F MaskTransform;
        public float Opacity;
        public IntPtr OpacityBrush;
        public int LayerOptions;
    }

    [ComImport, Guid("06152247-6f50-465a-9245-118bfd3b6007"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ID2D1Factory
    {
        void ReloadSystemMetrics();
        void GetDesktopDpi();
        void CreateRectangleGeometry();
        void CreateRoundedRectangleGeometry();
        void CreateEllipseGeometry();
        void CreateGeometryGroup();
        void CreateTransformedGeometry();
        void CreatePathGeometry();
        void CreateStrokeStyle();
        void CreateDrawingStateBlock();
        void CreateWicBitmapRenderTarget();
        [PreserveSig] int CreateHwndRenderTarget([In] ref D2D_RENDER_TARGET_PROPERTIES renderTargetProperties,
            [In] ref D2D_HWND_RENDER_TARGET_PROPERTIES hwndProperties, out ID2D1HwndRenderTarget renderTarget);
        void CreateDxgiSurfaceRenderTarget();
        void CreateDCRenderTarget();
    }

    [ComImport, Guid("a2296057-ea42-4099-983b-539fb6505426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ID2D1Bitmap
    {
        void GetFactory();
        void GetSize();
        void GetPixelSize();
        void GetPixelFormat();
        void GetDpi();
        void CopyFromBitmap();
        void CopyFromRenderTarget();
        [PreserveSig] int CopyFromMemory([In] ref D2D_RECT_U dstRect, IntPtr srcData, uint pitch);
    }

    [ComImport, Guid("2cd906a9-12e2-11dc-9fed-001143a055f9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ID2D1SolidColorBrush
    {
        // ID2D1Resource
        void GetFactory();
        // ID2D1Brush
        void SetOpacity();
        void SetTransform();
        void GetOpacity();
        void GetTransform();
        // ID2D1SolidColorBrush
        [PreserveSig] void SetColor([In] ref D2D_COLOR_F color);
    }

    [ComImport, Guid("2cd90698-12e2-11dc-9fed-001143a055f9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ID2D1HwndRenderTarget
    {
        // ID2D1Resource
        void GetFactory();
        // ID2D1RenderTarget
        [PreserveSig] int CreateBitmap(D2D_SIZE_U size, IntPtr srcData, uint pitch,
            [In] ref D2D_BITMAP_PROPERTIES bitmapProperties, out ID2D1Bitmap bitmap);
        void CreateBitmapFromWicBitmap();
        void CreateSharedBitmap();
        void CreateBitmapBrush();
        [PreserveSig] int CreateSolidColorBrush([In] ref D2D_COLOR_F color, IntPtr brushProperties, out IntPtr brush);
        void CreateGradientStopCollection();
        void CreateLinearGradientBrush();
        void CreateRadialGradientBrush();
        void CreateCompatibleRenderTarget();
        void CreateLayer();
        void CreateMesh();
        [PreserveSig] void DrawLine(D2D_POINT_2F point0, D2D_POINT_2F point1, IntPtr brush, float strokeWidth, IntPtr strokeStyle);
        void DrawRectangle();
        [PreserveSig] void FillRectangle([In] ref D2D_RECT_F rect, IntPtr brush);
        void DrawRoundedRectangle();
        void FillRoundedRectangle();
        [PreserveSig] void DrawEllipse([In] ref D2D_ELLIPSE ellipse, IntPtr brush, float strokeWidth, IntPtr strokeStyle);
        [PreserveSig] void FillEllipse([In] ref D2D_ELLIPSE ellipse, IntPtr brush);
        void DrawGeometry();
        void FillGeometry();
        void FillMesh();
        void FillOpacityMask();
        [PreserveSig] void DrawBitmap(IntPtr bitmap, [In] ref D2D_RECT_F destinationRectangle, float opacity,
            int interpolationMode, [In] ref D2D_RECT_F sourceRectangle);
        void DrawText();
        void DrawTextLayout();
        void DrawGlyphRun();
        [PreserveSig] void SetTransform([In] ref D2D_MATRIX_3X2_F transform);
        void GetTransform();
        [PreserveSig] void SetAntialiasMode(int antialiasMode);
        void GetAntialiasMode();
        void SetTextAntialiasMode();
        void GetTextAntialiasMode();
        void SetTextRenderingParams();
        void GetTextRenderingParams();
        void SetTags();
        void GetTags();
        [PreserveSig] void PushLayer([In] ref D2D_LAYER_PARAMETERS layerParameters, IntPtr layer);
        [PreserveSig] void PopLayer();
        void Flush();
        void SaveDrawingState();
        void RestoreDrawingState();
        [PreserveSig] void PushAxisAlignedClip([In] ref D2D_RECT_F clipRect, int antialiasMode);
        [PreserveSig] void PopAxisAlignedClip();
        [PreserveSig] void Clear([In] ref D2D_COLOR_F clearColor);
        [PreserveSig] void BeginDraw();
        [PreserveSig] int EndDraw(IntPtr tag1, IntPtr tag2);
        void GetPixelFormat();
        void SetDpi();
        void GetDpi();
        void GetSize();
        void GetPixelSize();
        void GetMaximumBitmapSize();
        void IsSupported();
        // ID2D1HwndRenderTarget
        [PreserveSig] int CheckWindowState();
        [PreserveSig] int Resize([In] ref D2D_SIZE_U pixelSize);
        [PreserveSig] IntPtr GetHwnd();
    }

    internal static class D2D
    {
        public const int DXGI_FORMAT_B8G8R8A8_UNORM = 87;
        public const int ALPHA_MODE_PREMULTIPLIED = 1;
        public const int PRESENT_OPTIONS_IMMEDIATELY = 2;
        public const int INTERPOLATION_NEAREST = 0, INTERPOLATION_LINEAR = 1;
        public const int ANTIALIAS_PER_PRIMITIVE = 0, ANTIALIAS_ALIASED = 1;

        [DllImport("d2d1.dll", ExactSpelling = true)]
        private static extern int D2D1CreateFactory(int factoryType, [In] ref Guid riid, IntPtr options,
            [MarshalAs(UnmanagedType.Interface)] out ID2D1Factory factory);

        public static ID2D1Factory CreateFactory()
        {
            Guid iid = typeof(ID2D1Factory).GUID;
            ID2D1Factory factory;
            int hr = D2D1CreateFactory(0 /* single threaded */, ref iid, IntPtr.Zero, out factory);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            return factory;
        }

        public static D2D_BITMAP_PROPERTIES BitmapProperties()
        {
            var p = new D2D_BITMAP_PROPERTIES();
            p.PixelFormat.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            p.PixelFormat.AlphaMode = ALPHA_MODE_PREMULTIPLIED;
            p.DpiX = 96f;
            p.DpiY = 96f;
            return p;
        }

        public static void Release(object comObject)
        {
            if (comObject == null) return;
            try { Marshal.ReleaseComObject(comObject); } catch (Exception) { }
        }
    }
}

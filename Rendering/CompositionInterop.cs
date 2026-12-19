using System.Numerics;
using System.Runtime.InteropServices;
using Windows.Graphics.DirectX;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct2D;
using Windows.Win32.Graphics.Direct2D.Common;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Graphics.DirectWrite;
using WinRT;

namespace GlassShell.Rendering;

/// <summary>Glue between a plain Win32 HWND and Windows.UI.Composition (no XAML, no Windows App SDK).</summary>
internal static unsafe partial class CompositionInterop
{
    private static readonly Guid IID_ICompositorDesktopInterop = new("29E691FA-4567-4DCA-B319-D0F207EB6807");
    private static readonly Guid IID_ICompositorInterop = new("25297D5C-3AD4-4C9C-B5CF-E36A38512330");
    private static readonly Guid IID_ICompositionDrawingSurfaceInterop = new("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE");

    private static nint _dispatcherQueueController; // must outlive the Compositor
    private static CompositionGraphicsDevice? _graphicsDevice;

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions { public int Size, ThreadType, ApartmentType; }

    [LibraryImport("CoreMessaging.dll")]
    private static partial int CreateDispatcherQueueController(DispatcherQueueOptions options, out nint controller);

    /// <summary>Compositor requires a DispatcherQueue on the UI thread.</summary>
    public static void EnsureDispatcherQueue()
    {
        if (_dispatcherQueueController != 0) return;
        var opts = new DispatcherQueueOptions { Size = sizeof(DispatcherQueueOptions), ThreadType = 2 /*DQTYPE_THREAD_CURRENT*/, ApartmentType = 0 /*DQTAT_COM_NONE: Main is [STAThread]*/ };
        Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(opts, out _dispatcherQueueController));
    }

    public static DesktopWindowTarget CreateDesktopWindowTarget(Compositor compositor, HWND hwnd)
    {
        nint interop = QueryInterface(compositor, IID_ICompositorDesktopInterop);
        try
        {
            nint target;
            // ICompositorDesktopInterop::CreateDesktopWindowTarget(HWND, BOOL isTopmost, IDesktopWindowTarget**)
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, HWND, int, nint*, int>)(*(void***)interop)[3])(interop, hwnd, 1, &target));
            var result = DesktopWindowTarget.FromAbi(target);
            Marshal.Release(target);
            return result;
        }
        finally { Marshal.Release(interop); }
    }

    /// <summary>Tileable monochrome noise (grain). Avoids gradient banding on the glass.</summary>
    public static CompositionDrawingSurface CreateNoiseSurface(Compositor compositor, int size)
    {
        var pixels = new byte[size * size * 4];
        var rng = new Random(7);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte v = (byte)rng.Next(256);
            pixels[i] = pixels[i + 1] = pixels[i + 2] = v;
            pixels[i + 3] = 255;
        }
        return CreateImageSurface(compositor, pixels, size, size);
    }

    /// <summary>Premultiplied BGRA8 pixels → surface.</summary>
    public static CompositionDrawingSurface CreateImageSurface(Compositor compositor, byte[] bgra, int width, int height)
    {
        if (bgra.Length < width * height * 4) throw new ArgumentException("pixel buffer too small", nameof(bgra));
        return DrawSurface(compositor, width, height, ctx =>
        {
            var props = new D2D1_BITMAP_PROPERTIES
            {
                pixelFormat = new D2D1_PIXEL_FORMAT { format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED },
                dpiX = 96, dpiY = 96,
            };
            ID2D1Bitmap* bitmap;
            fixed (byte* p = bgra)
                ctx->CreateBitmap(new D2D_SIZE_U { width = (uint)width, height = (uint)height }, p, (uint)width * 4, &props, &bitmap);
            var dest = new D2D_RECT_F { right = width, bottom = height };
            ctx->DrawBitmap(bitmap, &dest, 1f, D2D1_BITMAP_INTERPOLATION_MODE.D2D1_BITMAP_INTERPOLATION_MODE_LINEAR, null);
            bitmap->Release();
        });
    }

    /// <summary>One line of text, vertically centered, trimmed with "…" to <paramref name="width"/> px. Sizes are physical px.</summary>
    public static CompositionDrawingSurface CreateTextSurface(Compositor compositor, string text, string font, float sizePx, bool bold, bool center, Windows.UI.Color color, int width, int height)
    {
        EnsureDWrite();
        IDWriteTextFormat* format;
        IDWriteInlineObject* ellipsis = null;
        fixed (char* family = font)
        fixed (char* locale = "")
            _dwrite->CreateTextFormat(family, null, bold ? DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_SEMI_BOLD : DWRITE_FONT_WEIGHT.DWRITE_FONT_WEIGHT_NORMAL,
                DWRITE_FONT_STYLE.DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_STRETCH.DWRITE_FONT_STRETCH_NORMAL, sizePx, locale, &format);
        try
        {
            format->SetWordWrapping(DWRITE_WORD_WRAPPING.DWRITE_WORD_WRAPPING_NO_WRAP);
            format->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT.DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
            format->SetTextAlignment(center ? DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_CENTER : DWRITE_TEXT_ALIGNMENT.DWRITE_TEXT_ALIGNMENT_LEADING);
            _dwrite->CreateEllipsisTrimmingSign(format, &ellipsis);
            var trimming = new DWRITE_TRIMMING { granularity = DWRITE_TRIMMING_GRANULARITY.DWRITE_TRIMMING_GRANULARITY_CHARACTER };
            format->SetTrimming(&trimming, ellipsis);
            nint fmt = (nint)format;
            return DrawSurface(compositor, width, height, ctx =>
            {
                ctx->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE.D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE); // ClearType needs an opaque target
                var c = new D2D1_COLOR_F { r = color.R / 255f, g = color.G / 255f, b = color.B / 255f, a = color.A / 255f };
                ID2D1SolidColorBrush* brush;
                ctx->CreateSolidColorBrush(&c, null, &brush);
                var rect = new D2D_RECT_F { right = width, bottom = height };
                fixed (char* s = text)
                    ctx->DrawText(s, (uint)text.Length, (IDWriteTextFormat*)fmt, &rect, (ID2D1Brush*)brush,
                        D2D1_DRAW_TEXT_OPTIONS.D2D1_DRAW_TEXT_OPTIONS_CLIP, DWRITE_MEASURING_MODE.DWRITE_MEASURING_MODE_NATURAL);
                brush->Release();
            });
        }
        finally
        {
            if (ellipsis != null) ellipsis->Release();
            format->Release();
        }
    }

    public delegate void DrawCallback(ID2D1DeviceContext* ctx);

    /// <summary>Allocates a surface and draws into it once, in local px coordinates starting at (0,0) on a transparent background.</summary>
    public static CompositionDrawingSurface DrawSurface(Compositor compositor, int width, int height, DrawCallback draw)
    {
        _graphicsDevice ??= CreateGraphicsDevice(compositor);
        var surface = _graphicsDevice.CreateDrawingSurface(new Windows.Foundation.Size(width, height), DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);

        nint drawing = QueryInterface(surface, IID_ICompositionDrawingSurfaceInterop);
        var vtbl = *(void***)drawing;
        try
        {
            ID2D1DeviceContext* ctx;
            Point offset;
            Guid iid = ID2D1DeviceContext.IID_Guid;
            // ICompositionDrawingSurfaceInterop::BeginDraw(RECT*, REFIID, void**, POINT*): the surface lives inside a shared atlas at `offset`
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, RECT*, Guid*, void**, Point*, int>)vtbl[3])(drawing, null, &iid, (void**)&ctx, &offset));
            try
            {
                var m = Matrix3x2.CreateTranslation(offset.X, offset.Y);
                ctx->SetTransform((D2D_MATRIX_3X2_F*)&m);
                var clip = new D2D_RECT_F { right = width, bottom = height };
                ctx->PushAxisAlignedClip(&clip, D2D1_ANTIALIAS_MODE.D2D1_ANTIALIAS_MODE_ALIASED);
                var transparent = default(D2D1_COLOR_F);
                ctx->Clear(&transparent);
                draw(ctx);
                ctx->PopAxisAlignedClip();
            }
            finally
            {
                ctx->Release();
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, int>)vtbl[4])(drawing)); // EndDraw
            }
        }
        finally { Marshal.Release(drawing); }
        return surface;
    }

    private static IDWriteFactory* _dwrite;

    private static void EnsureDWrite()
    {
        if (_dwrite != null) return;
        Guid iid = IDWriteFactory.IID_Guid;
        IDWriteFactory* factory;
        PInvoke.DWriteCreateFactory(DWRITE_FACTORY_TYPE.DWRITE_FACTORY_TYPE_SHARED, &iid, (void**)&factory).ThrowOnFailure();
        _dwrite = factory;
    }

    // shortcut: no device-lost handling (GPU reset/driver update leaves the grain blank), add CompositionGraphicsDevice.RenderingDeviceReplaced when grain matters.
    private static CompositionGraphicsDevice CreateGraphicsDevice(Compositor compositor)
    {
        ID3D11Device* d3d;
        // WARP, not HARDWARE: a hardware device loads the GPU user-mode driver (~55 MB, 40+ threads on NVIDIA) just to upload one 128px tile.
        PInvoke.D3D11CreateDevice(null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP, HMODULE.Null, D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            null, 0, PInvoke.D3D11_SDK_VERSION, &d3d, null, null).ThrowOnFailure();
        IDXGIDevice* dxgi;
        Guid iidDxgi = IDXGIDevice.IID_Guid;
        d3d->QueryInterface(&iidDxgi, (void**)&dxgi).ThrowOnFailure();
        ID2D1Device* d2d;
        PInvoke.D2D1CreateDevice(dxgi, null, &d2d).ThrowOnFailure();

        nint interop = QueryInterface(compositor, IID_ICompositorInterop);
        try
        {
            nint device;
            // ICompositorInterop::CreateGraphicsDevice(IUnknown* renderingDevice, ICompositionGraphicsDevice**)
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, void*, nint*, int>)(*(void***)interop)[5])(interop, d2d, &device));
            var result = CompositionGraphicsDevice.FromAbi(device);
            Marshal.Release(device);
            return result;
        }
        finally
        {
            Marshal.Release(interop);
            d2d->Release(); // the graphics device holds its own references
            dxgi->Release();
            d3d->Release();
        }
    }

    private static nint QueryInterface(object winrtObject, Guid iid)
    {
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(((IWinRTObject)winrtObject).NativeObject.ThisPtr, in iid, out nint p));
        return p;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }
}
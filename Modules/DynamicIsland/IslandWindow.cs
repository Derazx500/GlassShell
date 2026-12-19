using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GlassShell.Core;
using GlassShell.Rendering;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace GlassShell.Modules.DynamicIsland;

/// <summary>
/// Borderless, topmost, non-activating tool window (no taskbar button, no Alt+Tab) hosting the island.
/// WS_EX_NOREDIRECTIONBITMAP instead of WS_EX_LAYERED: DWM composes our visual tree directly, with no GDI surface.
/// The window is permanently sized for the expanded card; a window region keeps only the pill's area clickable,
/// so the empty corners never swallow clicks meant for the apps underneath.
/// </summary>
internal static unsafe class IslandWindow
{
    private const float CollapsedW = 220, CollapsedH = 38, ExpandedW = 380, ExpandedH = 100, TopMarginDip = 10;
    private const nuint ShrinkRegionTimer = 1;

    private static HWND _hwnd;
    private static float _scale;
    private static Vector2 _collapsedPx, _expandedPx;
    private static int _windowW;
    private static ContainerVisual _pill = null!;
    private static SpringVector2NaturalMotionAnimation _sizeSpring = null!;
    private static LiquidGlass _glass = null!;
    private static IslandContent _content = null!;
    private static MediaSession _media = null!;
    private static DesktopWindowTarget? _target; // must stay referenced or the visual tree detaches
    private static bool _trackingMouse, _expanded;

    public static void Run()
    {
        var hinstance = (HINSTANCE)(nint)PInvoke.GetModuleHandle((PCWSTR)null).Value;
        fixed (char* className = "GlassShell.Island")
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW),
                lpfnWndProc = &WndProc,
                hInstance = hinstance,
                hCursor = PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_ARROW),
                lpszClassName = className,
            };
            if (PInvoke.RegisterClassEx(&wc) == 0) throw new InvalidOperationException("RegisterClassEx failed");
            _hwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_NOACTIVATE | WINDOW_EX_STYLE.WS_EX_NOREDIRECTIONBITMAP,
                className, className, WINDOW_STYLE.WS_POPUP, 0, 0, 1, 1, HWND.Null, HMENU.Null, hinstance, null);
        }
        if (_hwnd.IsNull) throw new InvalidOperationException("CreateWindowEx failed");

        SetDwm(DWMWINDOWATTRIBUTE.DWMWA_USE_HOSTBACKDROPBRUSH, 1); // lets the compositor sample the desktop behind us
        SetDwm(DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE, (uint)DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_DONOTROUND);
        SetDwm(DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR, PInvoke.DWMWA_COLOR_NONE);

        // shortcut: sized for the primary monitor's DPI at startup; handle WM_DPICHANGED when the island learns to follow the active monitor.
        _scale = PInvoke.GetDpiForWindow(_hwnd) / 96f;
        _collapsedPx = Round(new Vector2(CollapsedW, CollapsedH) * _scale);
        _expandedPx = Round(new Vector2(ExpandedW, ExpandedH) * _scale);
        _windowW = (int)_expandedPx.X;
        int x = (PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN) - _windowW) / 2, y = (int)MathF.Round(TopMarginDip * _scale);
        PInvoke.SetWindowPos(_hwnd, HWND.HWND_TOPMOST, x, y, _windowW, (int)_expandedPx.Y, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        SetRegion(_collapsedPx);

        CompositionInterop.EnsureDispatcherQueue();
        UiThread.Install();
        var compositor = new Compositor();
        _target = CompositionInterop.CreateDesktopWindowTarget(compositor, _hwnd);
        var root = compositor.CreateContainerVisual();
        _target.Root = root;

        _pill = compositor.CreateContainerVisual();
        _pill.Size = _collapsedPx;
        var center = compositor.CreateExpressionAnimation("Vector3((W - this.Target.Size.X) * 0.5, 0, 0)"); // stays centered while it grows
        center.SetScalarParameter("W", _windowW);
        _pill.StartAnimation("Offset", center);
        root.Children.InsertAtTop(_pill);

        // Slightly underdamped: the card overshoots a hair and settles, like a physical object.
        _sizeSpring = compositor.CreateSpringVector2Animation();
        _sizeSpring.DampingRatio = 0.72f;
        _sizeSpring.Period = TimeSpan.FromMilliseconds(60);

        _glass = new LiquidGlass(compositor, _pill, maxCornerRadius: 28 * _scale);
        _content = new IslandContent(compositor, _glass.Content, _scale, CollapsedW, ExpandedW);

        _media = new MediaSession((int)MathF.Round(IslandContent.ArtDip * _scale));
        _media.Changed += info =>
        {
            _content.Update(info);
            if (info == null) Collapse();
        };
        StartMedia();

        FullscreenDetector.Start(fullscreen => PInvoke.ShowWindow(_hwnd, fullscreen ? SHOW_WINDOW_CMD.SW_HIDE : SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE));

        MSG msg;
        while (PInvoke.GetMessage(&msg, HWND.Null, 0, 0) > 0) // blocks: 0% CPU while idle
        {
            PInvoke.TranslateMessage(&msg);
            PInvoke.DispatchMessage(&msg);
        }
    }

    // SMTC unavailable (e.g. N editions without Media Feature Pack): the island stays a plain pill.
    private static void StartMedia() => _media.StartAsync().ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

    private static void Expand()
    {
        if (_expanded || _content.Media == null) return;
        _expanded = true;
        PInvoke.KillTimer(_hwnd, ShrinkRegionTimer);
        SetRegion(_expandedPx);
        SpringTo(_expandedPx);
        _content.SetExpanded(true);
    }

    private static void Collapse()
    {
        if (!_expanded) return;
        _expanded = false;
        SpringTo(_collapsedPx);
        _content.SetExpanded(false);
        // The region clips rendering too: shrink it only once the spring has (nearly) settled.
        PInvoke.SetTimer(_hwnd, ShrinkRegionTimer, 450, null);
    }

    private static void SpringTo(Vector2 size)
    {
        _sizeSpring.FinalValue = size;
        _pill.StartAnimation("Size", _sizeSpring);
    }

    private static Vector2 PillOrigin(Vector2 size) => new((_windowW - size.X) / 2, 0);

    private static void SetRegion(Vector2 size)
    {
        var o = PillOrigin(size);
        PInvoke.SetWindowRgn(_hwnd, PInvoke.CreateRectRgn((int)o.X, 0, (int)(o.X + size.X), (int)size.Y), true); // the system owns the region afterwards
    }

    private static void SetDwm(DWMWINDOWATTRIBUTE attribute, uint value) =>
        PInvoke.DwmSetWindowAttribute(_hwnd, attribute, &value, sizeof(uint));

    private static Vector2 Round(Vector2 v) => new(MathF.Round(v.X), MathF.Round(v.Y));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT WndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        var point = new Vector2((short)(lParam.Value & 0xFFFF), (short)((lParam.Value >> 16) & 0xFFFF));
        var size = _expanded ? _expandedPx : _collapsedPx;
        switch (msg)
        {
            case PInvoke.WM_MOUSEMOVE:
                if (!_trackingMouse)
                {
                    var tme = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TRACKMOUSEEVENT_FLAGS.TME_LEAVE, hwndTrack = hwnd };
                    _trackingMouse = PInvoke.TrackMouseEvent(ref tme);
                    Expand();
                    size = _expanded ? _expandedPx : _collapsedPx;
                }
                _glass.PointerMoved((point - PillOrigin(size)) / size);
                return (LRESULT)0;
            case PInvoke.WM_MOUSELEAVE:
                _trackingMouse = false;
                _glass.PointerExited();
                Collapse();
                return (LRESULT)0;
            case PInvoke.WM_LBUTTONUP:
                switch (_content.HitTest(point - PillOrigin(size)))
                {
                    case IslandButton.Previous: _media.Previous(); break;
                    case IslandButton.PlayPause: _media.TogglePlayPause(); break;
                    case IslandButton.Next: _media.Next(); break;
                    default: Expand(); break; // click works too (pen/touch never hover)
                }
                return (LRESULT)0;
            case PInvoke.WM_TIMER when wParam.Value == ShrinkRegionTimer:
                PInvoke.KillTimer(hwnd, ShrinkRegionTimer);
                if (!_expanded) SetRegion(_collapsedPx);
                return (LRESULT)0;
            case PInvoke.WM_RBUTTONUP: // no tray icon yet: right-click the island to quit
                PInvoke.DestroyWindow(hwnd);
                return (LRESULT)0;
            case PInvoke.WM_DESTROY:
                PInvoke.PostQuitMessage(0);
                return (LRESULT)0;
        }
        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }
}

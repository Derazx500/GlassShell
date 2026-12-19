using System.Numerics;
using GlassShell.Rendering;
using Windows.UI;
using Windows.UI.Composition;

namespace GlassShell.Modules.DynamicIsland;

internal enum IslandButton { None, Previous, PlayPause, Next }

/// <summary>
/// What sits on the glass. Two layers that crossfade:
///   collapsed (pill):  [art] Titleâ€¦
///   expanded (card):   [ART]  Title / Artist / â® â¯ â­
/// All layout constants are DIPs, multiplied by <see cref="_s"/> into physical px.
/// </summary>
internal sealed class IslandContent
{
    public const float ArtDip = 76;
    private const string Font = "Segoe UI Variable Text", IconFont = "Segoe Fluent Icons";
    private const string GlyphPrevious = "\uE892", GlyphPlay = "\uE768", GlyphPause = "\uE769", GlyphNext = "\uE893";
    private static readonly Color TitleColor = Color.FromArgb(245, 255, 255, 255), ArtistColor = Color.FromArgb(160, 255, 255, 255);

    // Expanded layout (DIP, pill-local)
    private const float Pad = 12, TextX = Pad + ArtDip + 12, ButtonY = 60, ButtonSize = 34;
    private static readonly float[] ButtonX = [TextX - 8, TextX - 8 + 44, TextX - 8 + 88];

    private readonly Compositor _c;
    private readonly float _s;
    private readonly float _expandedWidthDip;
    private readonly ContainerVisual _collapsed, _expanded;
    private readonly SpriteVisual _smallArt, _smallTitle, _bigArt, _title, _artist, _playPause;
    private readonly CompositionSurfaceBrush _playBrush, _pauseBrush;
    private readonly ScalarKeyFrameAnimation _fadeIn, _fadeOut;
    private bool _expandedShown;

    public MediaInfo? Media { get; private set; }

    public IslandContent(Compositor compositor, ContainerVisual host, float scale, float collapsedWidthDip, float expandedWidthDip)
    {
        _c = compositor;
        _s = scale;
        _expandedWidthDip = expandedWidthDip;

        _collapsed = _c.CreateContainerVisual();
        _smallArt = Sprite(_collapsed, 7, 7, 24, 24, cornerDip: 12);
        _smallTitle = Sprite(_collapsed, 40, 0, collapsedWidthDip - 40 - 16, 38);
        host.Children.InsertAtTop(_collapsed);

        _expanded = _c.CreateContainerVisual();
        _expanded.Opacity = 0;
        _bigArt = Sprite(_expanded, Pad, Pad, ArtDip, ArtDip, cornerDip: 14);
        _title = Sprite(_expanded, TextX, 12, expandedWidthDip - TextX - 16, 22);
        _artist = Sprite(_expanded, TextX, 34, expandedWidthDip - TextX - 16, 20);
        Icon(Sprite(_expanded, ButtonX[0], ButtonY, ButtonSize, ButtonSize), GlyphPrevious);
        _playPause = Sprite(_expanded, ButtonX[1], ButtonY, ButtonSize, ButtonSize);
        Icon(Sprite(_expanded, ButtonX[2], ButtonY, ButtonSize, ButtonSize), GlyphNext);
        _playBrush = IconBrush(GlyphPlay);
        _pauseBrush = IconBrush(GlyphPause);
        host.Children.InsertAtTop(_expanded);

        _fadeIn = Fade(1, delayMs: 90);  // let the card grow a bit before content appears
        _fadeOut = Fade(0, delayMs: 0);
        Update(null);
    }

    public void Update(MediaInfo? media)
    {
        Media = media;
        _collapsed.IsVisible = media != null;
        if (media == null) return;

        int artPx = Px(ArtDip);
        var art = media.Art != null ? _c.CreateSurfaceBrush(CompositionInterop.CreateImageSurface(_c, media.Art, artPx, artPx)) : null;
        _bigArt.Brush = art ?? (CompositionBrush)_c.CreateColorBrush(Color.FromArgb(40, 255, 255, 255));
        _smallArt.Brush = _bigArt.Brush;

        _smallTitle.Brush = Text(media.Title, 12.5f, bold: true, TitleColor, _smallTitle.Size);
        _title.Brush = Text(media.Title, 14.5f, bold: true, TitleColor, _title.Size);
        _artist.Brush = Text(media.Artist, 12.5f, bold: false, ArtistColor, _artist.Size);
        _playPause.Brush = media.IsPlaying ? _pauseBrush : _playBrush;
    }

    public void SetExpanded(bool expanded)
    {
        if (expanded == _expandedShown) return;
        _expandedShown = expanded;
        _expanded.StartAnimation("Opacity", expanded ? _fadeIn : _fadeOut);
        _collapsed.StartAnimation("Opacity", expanded ? _fadeOut : _fadeIn);
    }

    /// <summary><paramref name="local"/> in pill-local px, measured against the expanded layout.</summary>
    public IslandButton HitTest(Vector2 local)
    {
        if (!_expandedShown || Media == null) return IslandButton.None;
        var p = local / _s;
        if (p.Y < ButtonY || p.Y > ButtonY + ButtonSize) return IslandButton.None;
        for (int i = 0; i < ButtonX.Length; i++)
            if (p.X >= ButtonX[i] && p.X <= ButtonX[i] + ButtonSize) return (IslandButton)(i + 1);
        return IslandButton.None;
    }

    private int Px(float dip) => (int)MathF.Round(dip * _s);

    private SpriteVisual Sprite(ContainerVisual parent, float x, float y, float w, float h, float cornerDip = 0)
    {
        var v = _c.CreateSpriteVisual();
        v.Offset = new Vector3(Px(x), Px(y), 0);
        v.Size = new Vector2(Px(w), Px(h));
        if (cornerDip > 0)
        {
            var shape = _c.CreateRoundedRectangleGeometry();
            shape.Size = v.Size;
            shape.CornerRadius = new Vector2(cornerDip * _s);
            v.Clip = _c.CreateGeometricClip(shape);
        }
        parent.Children.InsertAtTop(v);
        return v;
    }

    private CompositionSurfaceBrush Text(string text, float sizeDip, bool bold, Color color, Vector2 sizePx) =>
        _c.CreateSurfaceBrush(CompositionInterop.CreateTextSurface(_c, text, Font, sizeDip * _s, bold, center: false, color, (int)sizePx.X, (int)sizePx.Y));

    private CompositionSurfaceBrush IconBrush(string glyph) =>
        _c.CreateSurfaceBrush(CompositionInterop.CreateTextSurface(_c, glyph, IconFont, 18 * _s, bold: false, center: true, TitleColor, Px(ButtonSize), Px(ButtonSize)));

    private void Icon(SpriteVisual v, string glyph) => v.Brush = IconBrush(glyph);

    private ScalarKeyFrameAnimation Fade(float to, int delayMs)
    {
        var a = _c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1f, to, _c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0f, 1f)));
        a.Duration = TimeSpan.FromMilliseconds(to > 0 ? 220 : 120);
        a.DelayTime = TimeSpan.FromMilliseconds(delayMs);
        return a;
    }
}

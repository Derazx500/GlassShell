using System.Numerics;
using Windows.Graphics.Effects;
using Windows.UI;
using Windows.UI.Composition;

namespace GlassShell.Rendering;

/// <summary>
/// "Liquid Glass" material applied to a container visual whose Size may animate. Layers, bottom to top:
///   1. DWM host backdrop (blur pass #1, done by DWM) → our Gaussian pass #2; on top, a VisualSurface of that
///      → saturation boost → chromatic split (R/G/B magnified by slightly different amounts: zero at center, ~1px at the rim, like a lens)
///   2. dark tint, 3. top sheen, 4. tiled grain, [<see cref="Content"/>], 5. 1px specular rim whose hotspot springs toward the cursor.
/// Every size-dependent value is an ExpressionAnimation on pill.Size, so a single spring on Size reshapes the whole
/// material inside DWM's compositor: no render loop of ours, frames only while something moves, 0 when idle.
/// </summary>
internal sealed class LiquidGlass
{
    private const float ChromaticSpread = 0.012f; // red magnification at the rim; green gets half, blue none
    private const float Saturation = 1.35f;
    private static readonly string[] SplitSources = ["r", "g", "b"];
    private static readonly Vector2 RimRest = new(0.5f, -0.2f); // light from above when the cursor is away

    private readonly Compositor _c;
    private readonly ContainerVisual _pill;
    private readonly float _maxCornerRadius;
    private readonly CompositionRadialGradientBrush _rim;
    private readonly SpringVector2NaturalMotionAnimation _rimSpring;

    /// <summary>Visuals placed here sit above the glass and below the rim, in pill-local px.</summary>
    public ContainerVisual Content { get; }

    public LiquidGlass(Compositor compositor, ContainerVisual pill, float maxCornerRadius)
    {
        _c = compositor;
        _pill = pill;
        _maxCornerRadius = maxCornerRadius;
        const string Radius = "Min(pill.Size.Y * 0.5, R)";

        var clipShape = _c.CreateRoundedRectangleGeometry();
        Bind(clipShape, "Size", "pill.Size");
        Bind(clipShape, "CornerRadius", $"Vector2({Radius}, {Radius})");
        pill.Clip = _c.CreateGeometricClip(clipShape);

        // 1a. Backdrop, blur pass #2 (DWM's host backdrop already did pass #1)
        var blur = _c.CreateEffectFactory(new D2DEffect(D2DClsid.GaussianBlur, [new CompositionEffectSourceParameter("backdrop")],
            6f, 1u /*OPTIMIZATION_BALANCED*/, 1u /*BORDER_MODE_HARD: no dark fringe*/)).CreateBrush();
        blur.SetSourceParameter("backdrop", _c.CreateHostBackdropBrush());
        var blurVisual = Fill(blur);
        pill.Children.InsertAtTop(blurVisual);

        // 1b. Saturation + chromatic split over a VisualSurface of 1a. Composition rejects blur + split in one graph
        // ("too complex"), and backdrop brushes can't be transformed, but a surface brush can.
        var blurSurface = _c.CreateVisualSurface();
        blurSurface.SourceVisual = blurVisual;
        Bind(blurSurface, "SourceSize", "pill.Size");
        var split = _c.CreateEffectFactory(BuildChromaticSplit(), ["R.TransformMatrix", "G.TransformMatrix"]).CreateBrush();
        foreach (var name in SplitSources) split.SetSourceParameter(name, _c.CreateSurfaceBrush(blurSurface));
        // Lens scale about the (moving) center: m31/m32 = center * (1 - s)
        const string LensMatrix = "Matrix3x2(S, 0, 0, S, pill.Size.X * 0.5 * (1 - S), pill.Size.Y * 0.5 * (1 - S))";
        Bind(split, "R.TransformMatrix", LensMatrix, 1 + ChromaticSpread);
        Bind(split, "G.TransformMatrix", LensMatrix, 1 + ChromaticSpread / 2);
        pill.Children.InsertAtTop(Fill(split));

        // 2. Tint: keeps white content readable on any wallpaper
        pill.Children.InsertAtTop(Fill(_c.CreateColorBrush(Color.FromArgb(70, 12, 12, 16))));

        // 3. Sheen: light pooling on the upper half of the curved surface
        var sheen = _c.CreateLinearGradientBrush();
        sheen.StartPoint = new Vector2(0.5f, 0f);
        sheen.EndPoint = new Vector2(0.5f, 0.6f);
        sheen.ColorStops.Add(_c.CreateColorGradientStop(0f, Color.FromArgb(38, 255, 255, 255)));
        sheen.ColorStops.Add(_c.CreateColorGradientStop(1f, Color.FromArgb(0, 255, 255, 255)));
        pill.Children.InsertAtTop(Fill(sheen));

        // 4. Grain: 128px noise tile wrapped by a D2D Border effect
        var noise = _c.CreateSurfaceBrush(CompositionInterop.CreateNoiseSurface(_c, 128));
        noise.Stretch = CompositionStretch.None;
        noise.HorizontalAlignmentRatio = 0;
        noise.VerticalAlignmentRatio = 0;
        var tile = new D2DEffect(D2DClsid.Border, [new CompositionEffectSourceParameter("noise")], 1u, 1u); // EDGE_MODE_WRAP x/y
        var grain = _c.CreateEffectFactory(tile).CreateBrush();
        grain.SetSourceParameter("noise", noise);
        var grainVisual = Fill(grain);
        grainVisual.Opacity = 0.045f;
        pill.Children.InsertAtTop(grainVisual);

        Content = _c.CreateContainerVisual();
        Content.RelativeSizeAdjustment = Vector2.One;
        pill.Children.InsertAtTop(Content);

        // 5. Specular rim: exactly 1 physical px (sizes here are physical pixels)
        _rim = _c.CreateRadialGradientBrush();
        _rim.EllipseCenter = RimRest;
        _rim.EllipseRadius = new Vector2(0.6f, 1.8f);
        _rim.ColorStops.Add(_c.CreateColorGradientStop(0f, Color.FromArgb(235, 255, 255, 255)));
        _rim.ColorStops.Add(_c.CreateColorGradientStop(1f, Color.FromArgb(45, 255, 255, 255)));
        var rimShape = _c.CreateRoundedRectangleGeometry();
        rimShape.Offset = new Vector2(0.5f);
        Bind(rimShape, "Size", "pill.Size - Vector2(1, 1)");
        Bind(rimShape, "CornerRadius", $"Vector2({Radius} - 0.5, {Radius} - 0.5)");
        var stroke = _c.CreateSpriteShape(rimShape);
        stroke.StrokeBrush = _rim;
        stroke.StrokeThickness = 1f;
        var rim = _c.CreateShapeVisual();
        rim.RelativeSizeAdjustment = Vector2.One;
        rim.Shapes.Add(stroke);
        pill.Children.InsertAtTop(rim);

        _rimSpring = _c.CreateSpringVector2Animation();
        _rimSpring.DampingRatio = 0.75f;
        _rimSpring.Period = TimeSpan.FromMilliseconds(55);
    }

    /// <summary>Cursor position relative to the pill (0..1 on each axis). The rim's hotspot springs toward it.</summary>
    public void PointerMoved(Vector2 relative) => SpringRimTo(relative);

    public void PointerExited() => SpringRimTo(RimRest);

    private void SpringRimTo(Vector2 target)
    {
        _rimSpring.FinalValue = target;
        _rim.StartAnimation(nameof(CompositionRadialGradientBrush.EllipseCenter), _rimSpring);
    }

    private void Bind(CompositionObject target, string property, string expression, float s = 0)
    {
        var e = _c.CreateExpressionAnimation(expression);
        e.SetReferenceParameter("pill", _pill);
        e.SetScalarParameter("R", _maxCornerRadius);
        e.SetScalarParameter("S", s);
        target.StartAnimation(property, e);
    }

    private SpriteVisual Fill(CompositionBrush brush)
    {
        var v = _c.CreateSpriteVisual();
        v.RelativeSizeAdjustment = Vector2.One;
        v.Brush = brush;
        return v;
    }

    private static IGraphicsEffect BuildChromaticSplit()
    {
        IGraphicsEffectSource Channel(int channel, string? transformName)
        {
            // Composition only accepts tree-shaped graphs and a transformed parameter may be read once, so each channel has its own parameter;
            // and AffineTransform2D must sit directly on a parameter.
            IGraphicsEffectSource source = new CompositionEffectSourceParameter(SplitSources[channel]);
            if (transformName != null)
            {
                source = new D2DEffect(D2DClsid.AffineTransform2D, [source],
                    1u /*LINEAR*/, 1u /*BORDER_MODE_HARD*/, new float[] { 1, 0, 0, 1, 0, 0 } /*bound to pill.Size by an expression*/, 0f)
                { Name = transformName }.Animatable("TransformMatrix", 2);
            }
            return new D2DEffect(D2DClsid.ColorMatrix, [source], SaturatedChannel(channel), 1u /*ALPHA_MODE_PREMULTIPLIED*/, true /*clamp*/);
        }

        // Disjoint channels recombine exactly with Screen: 1-(1-r)(1-0) = r.
        var rg = new D2DEffect(D2DClsid.Blend, [Channel(0, "R"), Channel(1, "G")], 1u /*SCREEN*/);
        return new D2DEffect(D2DClsid.Blend, [rg, Channel(2, null)], 1u);
    }

    /// <summary>D2D 5x4 color matrix: saturation boost, keeping only one output channel (alpha passes through).</summary>
    private static float[] SaturatedChannel(int channel)
    {
        ReadOnlySpan<float> luma = [0.2126f, 0.7152f, 0.0722f];
        var m = new float[20]; // row = input (r,g,b,a,offset), column = output (r,g,b,a)
        for (int input = 0; input < 3; input++)
            m[input * 4 + channel] = (1 - Saturation) * luma[input] + (input == channel ? Saturation : 0);
        m[3 * 4 + 3] = 1;
        return m;
    }
}

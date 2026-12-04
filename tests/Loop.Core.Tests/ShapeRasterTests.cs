using Loop.Core.Rendering;

namespace Loop.Core.Tests;

public class ShapeRasterTests
{
    private static readonly Rgba Fill = new(0x1E, 0x90, 0xFF, 0x40);
    private static readonly Rgba Stroke = new(0x1E, 0x90, 0xFF, 0xD0);

    private static uint A(uint pixel) => pixel >> 24;

    /// <summary>Premultiplied pixel of an opaque-enough color, as the rasterizer writes it.</summary>
    private static uint Premultiplied(Rgba c)
    {
        static uint M(byte v, byte a) => (uint)Math.Round(v * (a / 255.0));
        return (uint)c.A << 24 | M(c.R, c.A) << 16 | M(c.G, c.A) << 8 | M(c.B, c.A);
    }

    private static uint[] Rect(int w, int h, int stride, double radius = 10, double border = 2)
    {
        var pixels = new uint[stride * h];
        ShapeRaster.RoundedRectangle(pixels, w, h, stride, radius, border, Fill, Stroke);
        return pixels;
    }

    [Fact]
    public void RoundedRectangle_FillsInside_StrokesBorder_ClearsCorners()
    {
        const int w = 200, h = 120;
        var p = Rect(w, h, w);

        Assert.Equal(Premultiplied(Fill), p[60 * w + 100]);   // middle
        Assert.Equal(Premultiplied(Stroke), p[60 * w + 0]);   // left border
        Assert.Equal(Premultiplied(Stroke), p[60 * w + 1]);
        Assert.Equal(Premultiplied(Fill), p[60 * w + 2]);     // just inside the 2 px border
        Assert.Equal(Premultiplied(Stroke), p[0 * w + 100]);  // top border
        Assert.Equal(Premultiplied(Stroke), p[(h - 1) * w + 100]);
        Assert.Equal(0u, p[0]);                               // outside the rounded corners
        Assert.Equal(0u, p[w - 1]);
        Assert.Equal(0u, p[(h - 1) * w]);
        Assert.Equal(0u, p[(h - 1) * w + w - 1]);
    }

    [Fact]
    public void RoundedRectangle_IsSymmetric()
    {
        const int w = 97, h = 61;
        var p = Rect(w, h, w, radius: 13.5, border: 3);
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            Assert.Equal(p[y * w + x], p[y * w + (w - 1 - x)]);
            Assert.Equal(p[y * w + x], p[(h - 1 - y) * w + x]);
        }
    }

    [Fact]
    public void RoundedRectangle_AntialiasesCorners()
    {
        const int w = 100;
        var p = Rect(w, 100, w, radius: 20, border: 2);
        // Along the corner's diagonal, alpha goes from 0 (outside) through partial values (the edge).
        var alphas = Enumerable.Range(0, 12).Select(i => A(p[i * w + i])).ToArray();
        Assert.Equal(0u, alphas[0]);
        Assert.Contains(alphas, a => a is > 0 and < 0xD0);
        Assert.True(alphas.Last() > 0);
    }

    [Fact]
    public void RoundedRectangle_PremultipliedChannelsNeverExceedAlpha()
    {
        var p = Rect(64, 48, 64, radius: 16, border: 2.5);
        foreach (var px in p)
        {
            var a = px >> 24;
            Assert.True(((px >> 16) & 0xFF) <= a && ((px >> 8) & 0xFF) <= a && (px & 0xFF) <= a, $"pixel {px:X8}");
        }
    }

    [Fact]
    public void RoundedRectangle_RespectsStride_AndLeavesPaddingAlone()
    {
        const int w = 40, h = 30, stride = 50;
        var p = new uint[stride * h];
        Array.Fill(p, 0xDEADBEEFu);
        ShapeRaster.RoundedRectangle(p, w, h, stride, 6, 2, Fill, Stroke);
        for (var y = 0; y < h; y++)
        for (var x = w; x < stride; x++)
            Assert.Equal(0xDEADBEEFu, p[y * stride + x]);
        Assert.Equal(Premultiplied(Fill), p[15 * stride + 20]);
    }

    [Fact]
    public void RoundedRectangle_MiddleRowsMatchAFullRedraw()
    {
        // The copied middle rows must equal what drawing each pixel would give.
        const int w = 30, h = 80;
        var p = Rect(w, h, w, radius: 8, border: 2);
        var row = p.AsSpan(40 * w, w).ToArray();
        for (var y = 12; y < h - 12; y++) Assert.Equal(row, p.AsSpan(y * w, w).ToArray());
        Assert.NotEqual(row, p.AsSpan(1 * w, w).ToArray()); // the border row differs
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 200)]
    [InlineData(200, 2)]
    public void RoundedRectangle_HandlesTinyShapes(int w, int h)
    {
        var p = Rect(w, h, w, radius: 10, border: 2);
        Assert.Equal(w * h, p.Length);
    }

    [Fact]
    public void RoundedRectangle_RejectsShortBuffers()
    {
        Assert.Throws<ArgumentException>(() => ShapeRaster.RoundedRectangle(new uint[10], 10, 2, 10, 1, 1, Fill, Stroke));
        Assert.Throws<ArgumentOutOfRangeException>(() => ShapeRaster.RoundedRectangle(new uint[100], 10, 2, 5, 1, 1, Fill, Stroke));
    }

    private static readonly Rgba Track = new(0x20, 0x20, 0x24, 0x99);
    private static readonly Rgba Accent = new(0x1E, 0x90, 0xFF, 0xFF);
    private static readonly Rgba Backdrop = new(0x10, 0x10, 0x12, 0x55);

    private static uint[] Ring(int size, int lit)
    {
        var colors = Enumerable.Repeat(Track, 9).ToArray();
        if (lit >= 0) colors[lit] = Accent;
        var p = new uint[size * size];
        ShapeRaster.DirectionRing(p, size, size, Backdrop, colors);
        return p;
    }

    /// <summary>The pixel at (DIP radius, degrees counter-clockwise from the right) on a ring drawn <paramref name="size"/> px wide.</summary>
    private static uint At(uint[] p, int size, double radius, double degrees)
    {
        var scale = size / ShapeRaster.Ring.Size;
        var rad = degrees * Math.PI / 180;
        var x = (int)Math.Floor((ShapeRaster.Ring.Size / 2 + radius * Math.Cos(rad)) * scale);
        var y = (int)Math.Floor((ShapeRaster.Ring.Size / 2 - radius * Math.Sin(rad)) * scale);
        return p[y * size + x];
    }

    [Theory]
    [InlineData(120)]
    [InlineData(180)] // 150 % scaling
    public void DirectionRing_LightsTheChosenSegment(int size)
    {
        const double mid = (ShapeRaster.Ring.OuterRadius + ShapeRaster.Ring.InnerRadius) / 2;
        for (var lit = 0; lit < 8; lit++)
        {
            var p = Ring(size, lit);
            Assert.Equal(Premultiplied(Accent), At(p, size, mid, lit * 45));
            var other = (lit + 4) % 8;
            Assert.NotEqual(Premultiplied(Accent), At(p, size, mid, other * 45));
        }
    }

    [Fact]
    public void DirectionRing_CenterAndGaps()
    {
        const int size = 240;
        var p = Ring(size, 8);
        Assert.Equal(Premultiplied(Accent), At(p, size, 0, 0));            // center dot
        var gap = At(p, size, ShapeRaster.Ring.OuterRadius - 2, 22.5);     // between two segments: only the backdrop
        Assert.Equal(0x55u, A(gap));
        Assert.Equal(0u, p[0]);                                            // outside the backdrop disc
    }

    [Fact]
    public void DirectionRing_NeedsNineColors()
    {
        Assert.Throws<ArgumentException>(() => ShapeRaster.DirectionRing(new uint[100], 10, 10, Backdrop, new Rgba[8]));
    }

    [Fact]
    public void Lerp_InterpolatesEachChannel()
    {
        var mid = Rgba.Lerp(new Rgba(0, 100, 200, 0), new Rgba(100, 200, 0, 255), 0.5);
        Assert.Equal(new Rgba(50, 150, 100, 128), mid);
        Assert.Equal(Track, Rgba.Lerp(Track, Accent, 0));
        Assert.Equal(Accent, Rgba.Lerp(Track, Accent, 2));
    }
}

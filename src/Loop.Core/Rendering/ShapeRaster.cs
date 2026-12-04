namespace Loop.Core.Rendering;

/// <summary>A straight (not premultiplied) color with alpha.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A)
{
    public static Rgba Transparent => default;

    /// <summary>Channel-wise interpolation; <paramref name="t"/> is clamped to [0, 1].</summary>
    public static Rgba Lerp(Rgba from, Rgba to, double t)
    {
        t = Math.Clamp(double.IsNaN(t) ? 1 : t, 0, 1);
        static byte L(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t, MidpointRounding.AwayFromZero);
        return new Rgba(L(from.R, to.R, t), L(from.G, to.G, t), L(from.B, to.B, t), L(from.A, to.A, t));
    }
}

/// <summary>
/// Draws Loop's overlay shapes, antialiased, into 32-bit premultiplied BGRA pixels: the format
/// UpdateLayeredWindow takes (a pixel's uint value is 0xAARRGGBB).
///
/// Loop draws its overlays on the CPU, into layered windows, on purpose: anything that renders with
/// Direct3D (WPF included, even in software mode) loads the GPU driver into the process and stops
/// hybrid-graphics laptops from switching their display between GPUs while Loop runs.
/// </summary>
public static class ShapeRaster
{
    /// <summary>A premultiplied color: channels 0–255 already multiplied by alpha (0–1).</summary>
    private readonly record struct Premul(float R, float G, float B, float A)
    {
        public static Premul Of(Rgba c, double coverage = 1)
        {
            var a = (float)(c.A / 255.0 * Math.Clamp(coverage, 0, 1));
            return new Premul(c.R * a, c.G * a, c.B * a, a);
        }

        public Premul Scale(double k) => new((float)(R * k), (float)(G * k), (float)(B * k), (float)(A * k));
        public Premul Plus(Premul o) => new(R + o.R, G + o.G, B + o.B, A + o.A);

        /// <summary>This color drawn over <paramref name="below"/>.</summary>
        public Premul Over(Premul below) => Plus(below.Scale(1 - A));

        public uint ToPixel()
        {
            var a = (int)Math.Round(Math.Clamp(A, 0, 1) * 255);
            if (a == 0) return 0;
            static uint C(float v, int max) => (uint)Math.Clamp((int)Math.Round(v), 0, max);
            return (uint)a << 24 | C(R, a) << 16 | C(G, a) << 8 | C(B, a);
        }
    }

    /// <summary>How much of a pixel a shape covers, from the signed distance (pixels, negative inside) of its center to the edge.</summary>
    private static double Coverage(double signedDistance) => Math.Clamp(0.5 - signedDistance, 0, 1);

    /// <summary>Signed distance from (x, y) to the rounded rectangle [0, w] × [0, h] with corner radius r.</summary>
    private static double RoundedRectDistance(double x, double y, double w, double h, double r)
    {
        if (w <= 0 || h <= 0) return double.PositiveInfinity;
        r = Math.Clamp(r, 0, Math.Min(w, h) / 2);
        var qx = Math.Abs(x - w / 2) - (w / 2 - r);
        var qy = Math.Abs(y - h / 2) - (h / 2 - r);
        var outside = Math.Sqrt(Math.Pow(Math.Max(qx, 0), 2) + Math.Pow(Math.Max(qy, 0), 2));
        var inside = Math.Min(Math.Max(qx, qy), 0);
        return outside + inside - r;
    }

    /// <summary>
    /// Fills a <paramref name="width"/> × <paramref name="height"/> image with a rounded rectangle
    /// that touches its edges: <paramref name="fill"/> inside, <paramref name="stroke"/> for a border
    /// <paramref name="border"/> pixels wide. Corners outside the shape are transparent.
    /// </summary>
    /// <param name="pixels">The image; row y starts at y × <paramref name="stride"/>.</param>
    /// <param name="stride">Pixels per row in <paramref name="pixels"/> (at least <paramref name="width"/>).</param>
    /// <param name="radius">Corner radius in pixels.</param>
    /// <param name="border">Border width in pixels.</param>
    public static void RoundedRectangle(Span<uint> pixels, int width, int height, int stride, double radius, double border, Rgba fill, Rgba stroke)
    {
        if (width <= 0 || height <= 0) return;
        if (stride < width) throw new ArgumentOutOfRangeException(nameof(stride), stride, "Stride is shorter than a row.");
        if (pixels.Length < (long)stride * (height - 1) + width) throw new ArgumentException("The pixel buffer is too small.", nameof(pixels));

        var half = Math.Min(width, height) / 2.0;
        radius = Math.Clamp(radius, 0, half);
        border = Math.Clamp(border, 0, half);
        var innerRadius = Math.Max(radius - border, 0);
        var f = Premul.Of(fill);
        var s = Premul.Of(stroke);

        uint Pixel(int x, int y)
        {
            double px = x + 0.5, py = y + 0.5;
            var outer = Coverage(RoundedRectDistance(px, py, width, height, radius));
            if (outer <= 0) return 0;
            var inner = Coverage(RoundedRectDistance(px - border, py - border, width - 2 * border, height - 2 * border, innerRadius));
            return f.Scale(inner).Plus(s.Scale(outer - inner)).ToPixel();
        }

        // Rows clear of the top and bottom edges (and their corners and border) are all alike:
        // draw one and copy it, so a display-sized preview costs little more than a memcpy.
        var edgeRows = (int)Math.Ceiling(Math.Max(radius, border)) + 1;
        Span<uint> middle = default;
        for (var y = 0; y < height; y++)
        {
            var row = pixels.Slice(y * stride, width);
            var isMiddle = y >= edgeRows && y < height - edgeRows;
            if (isMiddle && !middle.IsEmpty)
            {
                middle.CopyTo(row);
                continue;
            }
            for (var x = 0; x < width; x++) row[x] = Pixel(x, y);
            if (isMiddle) middle = row;
        }
    }

    /// <summary>The direction indicator's geometry, in DIPs on a <see cref="Size"/>-square canvas.</summary>
    public static class Ring
    {
        public const double Size = 120;
        public const double OuterRadius = 56, InnerRadius = 34, CenterRadius = 18, BackdropRadius = OuterRadius + 2;
        /// <summary>Half the angle each of the eight segments spans (they're 45° apart, so there's a small gap).</summary>
        public const double HalfSpan = 20;
    }

    /// <summary>
    /// Draws the radial direction indicator into a square image <paramref name="size"/> pixels wide:
    /// a translucent backdrop disc, eight ring segments (counter-clockwise from the right) and a center dot.
    /// </summary>
    /// <param name="segmentColors">Nine colors: the eight directions in order, then the center.</param>
    public static void DirectionRing(Span<uint> pixels, int size, int stride, Rgba backdrop, ReadOnlySpan<Rgba> segmentColors)
    {
        if (size <= 0) return;
        if (segmentColors.Length != 9) throw new ArgumentException("Need eight segment colors and the center's.", nameof(segmentColors));
        if (stride < size) throw new ArgumentOutOfRangeException(nameof(stride), stride, "Stride is shorter than a row.");
        if (pixels.Length < (long)stride * (size - 1) + size) throw new ArgumentException("The pixel buffer is too small.", nameof(pixels));

        var scale = size / Ring.Size; // pixels per DIP
        var colors = new Premul[9];
        for (var i = 0; i < 9; i++) colors[i] = Premul.Of(segmentColors[i]);
        var back = Premul.Of(backdrop);
        var halfSpan = Ring.HalfSpan * Math.PI / 180;

        for (var y = 0; y < size; y++)
        {
            var row = pixels.Slice(y * stride, size);
            for (var x = 0; x < size; x++)
            {
                // DIPs from the center, y up (so angles run counter-clockwise like Indicator.AngleOf).
                var dx = (x + 0.5) / scale - Ring.Size / 2;
                var dy = Ring.Size / 2 - (y + 0.5) / scale;
                var r = Math.Sqrt(dx * dx + dy * dy);

                var pixel = back.Scale(Coverage((r - Ring.BackdropRadius) * scale));

                // Ring band: inside both the outer and the inner circle's edges.
                var band = Coverage(Math.Max(r - Ring.OuterRadius, Ring.InnerRadius - r) * scale);
                if (band > 0)
                {
                    var angle = Math.Atan2(dy, dx);
                    for (var i = 0; i < 8; i++)
                    {
                        var off = Math.Abs(Math.IEEERemainder(angle - i * Math.PI / 4, 2 * Math.PI));
                        // Distance (DIPs) outside the segment's straight side; good near the edge, which is all antialiasing needs.
                        var outside = off - halfSpan >= Math.PI / 2 ? r : r * Math.Sin(off - halfSpan);
                        var coverage = Math.Min(band, Coverage(outside * scale));
                        if (coverage > 0) pixel = colors[i].Scale(coverage).Over(pixel);
                    }
                }

                var center = Coverage((r - Ring.CenterRadius) * scale);
                if (center > 0) pixel = colors[8].Scale(center).Over(pixel);
                row[x] = pixel.ToPixel();
            }
        }
    }
}

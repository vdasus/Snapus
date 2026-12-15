namespace Snapus.Tests;

public sealed class GeomTests
{
    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Geometry")]
    public void Span_NormalisesCorners()
    {
        Rc.Span(10, 20, 5, 2).Should().Be(new Rc(5, 2, 10, 20));
        Rc.Span(-5, -5, 3, 4).W.Should().Be(8);
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Geometry")]
    public void ArrowHead_IsSymmetricBehindTip()
    {
        var head = Geom.ArrowHead(new Pt(0, 0), new Pt(100, 0), 4f);

        // size = max(16, 12) = 16: base at x = 84, half-width 8.
        head.Should().Be((new Pt(84, 8), new Pt(84, -8)));
        Geom.ArrowHead(new Pt(5, 5), new Pt(5, 5), 4f).Should().BeNull();
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Geometry")]
    public void ArrowHead_NeverLongerThanLine()
    {
        Geom.ArrowHead(new Pt(0, 0), new Pt(0, 6), 8f)!.Value.A.Y.Should().Be(0f);
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Geometry")]
    public void WithBorder_AddsBothSides()
    {
        Geom.WithBorder(100, 50, 3).Should().Be((106, 56));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [Trait("Area", "Pixelate")]
    [InlineData(30, 20, 12)]
    [InlineData(400, 200, 50)]
    public void BlockSize_GrowsWithArea(int w, int h, int expected)
    {
        Geom.BlockSize(w, h).Should().Be(expected);
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Category", "Security")]
    [Trait("Area", "Pixelate")]
    public void Pixelate_FlattensBlocksAndDestroysDetail()
    {
        const int W = 24, H = 12;
        // Alternating black and white columns: text-like detail.
        var px = Enumerable.Range(0, W * H).SelectMany(i => i % 2 == 0 ? new byte[] { 0, 0, 0, 255 } : new byte[] { 255, 255, 255, 255 }).ToArray();

        Geom.Pixelate(px, W, H, 7);

        byte[] Pixel(int x, int y) => px.AsSpan((y * W + x) * 4, 3).ToArray();
        foreach (var (x, y) in new[] { (0, 0), (11, 11), (5, 7) })
            Pixel(x, y).Should().Equal(Pixel(0, 0));
        Pixel(0, 0).Should().OnlyContain(c => c >= 111 && c <= 144);
    }

    private static (int W, int H, byte[] Px) Solid(int w, int h, byte b, byte g, byte r)
    {
        var px = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i += 4)
            (px[i], px[i + 1], px[i + 2], px[i + 3]) = (b, g, r, 255);
        return (w, h, px);
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Append")]
    public void Stack_PutsPiecesBelowLeftAlignedWithWhiteGapAndBorder()
    {
        var (w, h, px) = Geom.Stack([Solid(4, 2, 10, 20, 30), Solid(2, 3, 40, 50, 60)], 1, 0xAABBCC);
        byte[] Pixel(int x, int y) => px.AsSpan((y * w + x) * 4, 4).ToArray();

        (w, h).Should().Be((6, 7));
        Pixel(0, 0).Should().Equal(0xCC, 0xBB, 0xAA, 255);
        Pixel(5, 6).Should().Equal(0xCC, 0xBB, 0xAA, 255);
        Pixel(1, 1).Should().Equal(10, 20, 30, 255);
        Pixel(4, 2).Should().Equal(10, 20, 30, 255);
        Pixel(1, 3).Should().Equal(40, 50, 60, 255);
        Pixel(2, 5).Should().Equal(40, 50, 60, 255);
        Pixel(3, 3).Should().Equal(255, 255, 255, 255);
        Pixel(4, 5).Should().Equal(255, 255, 255, 255);
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Append")]
    public void Stack_SinglePieceWithoutBorderIsUnchanged()
    {
        var piece = Solid(3, 2, 1, 2, 3);
        piece.Px[5] = 99;

        Geom.Stack([piece], 0, 0).Px.Should().Equal(piece.Px);
    }
}

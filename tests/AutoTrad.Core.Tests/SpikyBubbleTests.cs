using AutoTrad.Core.Analysis;
using AutoTrad.Core.Models;
using AutoTrad.Core.Rendering;
using OpenCvSharp;
using Xunit.Abstractions;

namespace AutoTrad.Core.Tests;

/// <summary>
/// Bulle « cri » envoyée par David (Fixtures/bulle-herissee.png, bulle 23) : contour fait de traits noirs
/// rayonnants, fond blanc de la page autour. L'intérieur fuyait par les fentes entre les traits, le centre
/// de la zone d'écriture tombait au bas de la bulle et la traduction y était écrite en tout petit.
/// </summary>
public class SpikyBubbleTests(ITestOutputHelper output)
{
    private static readonly string FixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "bulle-herissee.png");
    /// <summary>Cadre de la bulle 23 (toute la bulle, traits compris), à l'échelle de la capture agrandie ×2.</summary>
    private static readonly Box Frame = new(212, 74, 344, 254);
    /// <summary>Partie blanche de la bulle, à l'intérieur des traits (mesurée sur l'image).</summary>
    private static readonly Rect WhitePart = new(225, 95, 320, 195);
    private const string Translation = "Et maintenant, il trouve que 15 pierres spirituelles, c'est trop cher pour un truc qui lui plaît ?";

    [Fact]
    public void Interieur_ne_fuit_pas_par_les_traits()
    {
        using var img = Cv2.ImRead(FixturePath);
        using var shape = BubbleShape.Analyze(img, Frame);
        var inner = Cv2.BoundingRect(shape.Interior);
        output.WriteLine($"cadre {shape.Bounds}, intérieur {inner}, {shape.LetterCount} lettres de {shape.LetterHeight} px");

        Assert.Equal(Frame, shape.Bounds); // pas d'agrandissement : le cadre contient bien toute la bulle
        Assert.True(shape.LetterCount >= 10, $"{shape.LetterCount} lettres trouvées");
        // Coins du cadre (traits et fond de page) hors de l'intérieur.
        var ii = shape.Interior.GetGenericIndexer<byte>();
        Assert.Equal(0, ii[Frame.Height - 3, 3]);
        Assert.Equal(0, ii[Frame.Height - 3, Frame.Width - 4]);
    }

    [Fact]
    public void Traduction_centree_et_lisible()
    {
        using var img = Cv2.ImRead(FixturePath);
        using var shape = BubbleShape.Analyze(img, Frame);
        using var renderer = new TextRenderer();
        var layout = renderer.Layout(Translation, Frame, shape);
        foreach (var line in layout.Lines) output.WriteLine($"{layout.FontSize:F1} px : {line}");

        Assert.False(layout.Overflows);
        Assert.True(layout.FontSize >= 18, $"police de {layout.FontSize} px");
        var top = layout.Lines[0].Baseline - layout.FontSize * 0.75f;
        var bottom = layout.Lines[^1].Baseline;
        var middle = (top + bottom) / 2;
        var bubbleMiddle = WhitePart.Y + WhitePart.Height / 2f;
        Assert.True(Math.Abs(middle - bubbleMiddle) < WhitePart.Height * 0.15, $"bloc centré en {middle}, bulle en {bubbleMiddle}");
        foreach (var line in layout.Lines)
        {
            Assert.True(line.X >= WhitePart.Left && line.X + line.Width <= WhitePart.Right, $"ligne hors de la bulle : {line}");
            Assert.True(line.Baseline >= WhitePart.Top && line.Baseline <= WhitePart.Bottom, $"ligne hors de la bulle : {line}");
        }
    }

    [Fact]
    public void Zone_mesuree_inutilisable_repli_au_centre_du_cadre()
    {
        // Intérieur clair réduit à une mince bande en bas du cadre : la forme ne laisse pas la place d'écrire.
        using var img = new Mat(300, 400, MatType.CV_8UC3, Scalar.All(40));
        img.Rectangle(new Rect(60, 230, 280, 30), Scalar.All(255), -1);
        var frame = new Box(50, 40, 300, 240);
        using var shape = BubbleShape.Analyze(img, frame);
        using var renderer = new TextRenderer();
        var layout = renderer.Layout(Translation, frame, shape);
        foreach (var line in layout.Lines) output.WriteLine($"{layout.FontSize:F1} px : {line}");

        Assert.False(layout.Overflows);
        Assert.True(layout.FontSize > new TextStyle().MinFontSize);
        var middle = (layout.Lines[0].Baseline + layout.Lines[^1].Baseline) / 2;
        Assert.True(Math.Abs(middle - (frame.Y + frame.Height / 2f)) < frame.Height * 0.15, $"bloc centré en {middle}");
    }
}

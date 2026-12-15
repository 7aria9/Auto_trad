using AutoTrad.Core.Analysis;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using OpenCvSharp;
using Xunit.Abstractions;

namespace AutoTrad.Core.Tests;

/// <summary>
/// Cas envoyé par David : une bulle à cheval sur le bord d'une case. La bulle est un peu transparente, et le trait
/// du bord de case se voit à travers, en gris clair, au milieu du texte. Ce trait coupait l'intérieur en deux :
/// seule une moitié était effacée et la traduction y était écrite, l'autre moitié du texte anglais restait visible.
/// </summary>
public class CrossedBubbleTests(ITestOutputHelper output)
{
    private const int PanelBottom = 200;
    private static readonly Point Center = new(260, PanelBottom);
    private static readonly Size Axes = new(210, 120);
    /// <summary>Cadre qui contient toute la bulle.</summary>
    private static readonly Box Frame = new(40, 72, 440, 256);
    /// <summary>Comme le cadre agrandi par David : toute la hauteur, mais les côtés de la bulle dépassent.</summary>
    private static readonly Box NarrowFrame = new(80, 84, 360, 236);
    private static readonly string[] Lines = ["I'VE GOT", "THIS GIFT SET", "OF SPAM LYING AROUND.", "I'M NOT EVEN GONNA", "EAT IT..."];
    private static readonly int[] Baselines = [140, 172, 210, 242, 274];

    /// <param name="lineInside">Gris du trait vu à travers la bulle (null = celui du mélange à 80 %, 204) :
    /// sur la vraie page de David, le trait est plus foncé que sur sa capture réduite.</param>
    internal static Mat Create(int? lineInside = null)
    {
        var img = new Mat(new Size(520, 420), MatType.CV_8UC3, Scalar.All(255));
        // Case du haut : fond clair et un objet sombre, bord de case noir ; dessous, la marge blanche de la page.
        img.Rectangle(new Rect(0, 0, 520, PanelBottom), new Scalar(220, 232, 240), -1);
        img.Rectangle(new Rect(0, 0, 170, PanelBottom), new Scalar(110, 70, 90), -1);
        img.Line(new Point(0, PanelBottom), new Point(519, PanelBottom), Scalar.All(0), 2);

        // Bulle légèrement transparente : 80 % de blanc par-dessus le dessin (le bord de case reste visible).
        using var mask = new Mat(img.Size(), MatType.CV_8UC1, Scalar.All(0));
        mask.Ellipse(Center, Axes, 0, 0, 360, Scalar.All(255), -1, LineTypes.AntiAlias);
        using var white = new Mat(img.Size(), MatType.CV_8UC3, Scalar.All(255));
        using var blend = new Mat();
        Cv2.AddWeighted(white, 0.8, img, 0.2, 0, blend);
        blend.CopyTo(img, mask);
        if (lineInside is { } g)
        {
            using var line = new Mat(img.Size(), MatType.CV_8UC1, Scalar.All(0));
            line.Line(new Point(0, PanelBottom), new Point(519, PanelBottom), Scalar.All(255), 2);
            Cv2.BitwiseAnd(line, mask, line);
            img.SetTo(Scalar.All(g), line);
        }
        img.Ellipse(Center, Axes, 0, 0, 360, Scalar.All(0), 2, LineTypes.AntiAlias);

        for (var i = 0; i < Lines.Length; i++)
        {
            var size = Cv2.GetTextSize(Lines[i], HersheyFonts.HersheyDuplex, 0.8, 2, out _);
            img.PutText(Lines[i], new Point(Center.X - size.Width / 2, Baselines[i]), HersheyFonts.HersheyDuplex, 0.8, Scalar.All(0), 2, LineTypes.AntiAlias);
        }
        return img;
    }

    public static TheoryData<Box, int?> Frames => new()
    {
        { Frame, null }, { NarrowFrame, null },
        { Frame, 150 }, { NarrowFrame, 150 }, { Frame, 90 }, { NarrowFrame, 90 },
    };

    [Theory, MemberData(nameof(Frames))]
    public void Trait_du_bord_de_case_ne_coupe_pas_la_bulle(Box frame, int? lineInside)
    {
        using var img = Create(lineInside);
        using var shape = BubbleShape.Analyze(img, frame);
        var inner = Cv2.BoundingRect(shape.Interior);
        output.WriteLine($"cadre {shape.Bounds}, intérieur {inner}, {shape.LetterCount} lettres");

        // L'intérieur couvre les deux moitiés de la bulle, de part et d'autre du trait.
        Assert.True(shape.Bounds.Y + inner.Y < PanelBottom - 80, $"intérieur {inner}");
        Assert.True(shape.Bounds.Y + inner.Bottom > PanelBottom + 80, $"intérieur {inner}");
        // Chaque ligne de texte est dans le masque des lettres.
        foreach (var baseline in Baselines)
        {
            using var row = new Mat(shape.TextMask, new Rect(0, baseline - 14 - shape.Bounds.Y, shape.Bounds.Width, 12));
            Assert.True(Cv2.CountNonZero(row) > 50, $"ligne à {baseline} absente du masque");
        }
        // Le trait gris n'est pas pris pour du texte (à gauche du texte, entre le contour et la 3e ligne).
        using var line = new Mat(shape.TextMask, new Rect(60 - shape.Bounds.X, PanelBottom - 1 - shape.Bounds.Y, 28, 3));
        Assert.Equal(0, Cv2.CountNonZero(line));
    }

    [Theory, MemberData(nameof(Frames))]
    public void Tout_le_texte_est_efface(Box frame, int? lineInside)
    {
        using var img = Create(lineInside);
        using (var shape = BubbleShape.Analyze(img, frame)) new OpenCvTextEraser().Erase(img, shape);
        using var gray = img.CvtColor(ColorConversionCodes.BGR2GRAY);
        // Le trait du bord de case, lui, fait partie du dessin : il peut rester.
        gray.Rectangle(new Rect(0, PanelBottom - 2, gray.Width, 5), Scalar.All(255), -1);
        // Trait foncé : l'effacement OpenCV étale un peu de gris autour du trait sur la ligne qu'il traverse
        // (LaMa redessine le trait) ; cette ligne est vérifiée dans le masque des lettres par l'autre test.
        foreach (var baseline in lineInside is null ? Baselines : Baselines.Where(b => Math.Abs(b - PanelBottom) > 20))
        {
            using var row = new Mat(gray, new Rect(150, baseline - 16, 220, 18));
            using var dark = row.Threshold(100, 255, ThresholdTypes.BinaryInv);
            Assert.True(Cv2.CountNonZero(dark) < 10, $"texte restant à la ligne {baseline} : {Cv2.CountNonZero(dark)} px");
        }
    }

    [Fact]
    public void La_marge_blanche_hors_de_la_bulle_n_est_pas_prise()
    {
        using var img = Create();
        using var shape = BubbleShape.Analyze(img, Frame);
        var ii = shape.Interior.GetGenericIndexer<byte>();
        // Coins bas du cadre : marge blanche de la page, hors de la bulle.
        Assert.Equal(0, ii[Frame.Height - 3, 3]);
        Assert.Equal(0, ii[Frame.Height - 3, Frame.Width - 4]);
    }
}

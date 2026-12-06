using AutoTrad.Core.Analysis;
using AutoTrad.Core.Detection;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;
using OpenCvSharp;

namespace AutoTrad.Core.Tests;

/// <summary>
/// Page proche d'un vrai webtoon (Fixtures/generer-page-webtoon.py) : ciel avec nuages blancs,
/// marge blanche entre deux cases, deux bulles qui se chevauchent à cheval sur la marge,
/// contours fins de 2 px, fond de flammes rayé. Reproduit les défauts signalés sur une vraie page.
/// </summary>
public class WebtoonPageTests
{
    private static readonly string PagePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "webtoon-page.png");

    // Bulles dessinées par le script (x1, y1, x2, y2).
    private static readonly Box[] Expected =
    [
        new(380, 100, 260, 200),
        new(60, 820, 360, 240),
        new(300, 880, 400, 240),
        new(380, 1250, 300, 230),
    ];

    [Fact]
    public void Detects_EachBubble_Separately_IgnoringCloudsAndGutter()
    {
        using var page = Cv2.ImRead(PagePath);
        var found = new ContourBubbleDetector().Detect(page);

        Assert.Equal(4, found.Count);
        for (var i = 0; i < Expected.Length; i++)
            Assert.True(found.Any(f => f.Box.IoU(Expected[i]) > 0.75), $"bulle {i + 1} non trouvée : {string.Join(", ", found.Select(f => f.Box))}");
    }

    [Fact]
    public void TextMask_ExcludesBubbleOutline()
    {
        using var page = Cv2.ImRead(PagePath);
        foreach (var box in Expected)
        {
            using var shape = BubbleShape.Analyze(page, box.Inflate(3, 3));
            Assert.InRange(shape.LetterCount, 15, 80);
            // Aucune lettre retenue à moins de 6 px du bord de l'intérieur : le contour n'est jamais pris pour du texte.
            using var band = new Mat();
            using var inner = shape.Interior.Erode(Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(13, 13)));
            Cv2.Subtract(shape.Interior, inner, band);
            using var overlap = new Mat();
            Cv2.BitwiseAnd(band, shape.TextMask, overlap);
            Assert.True(Cv2.CountNonZero(overlap) < 10, $"contour pris pour du texte dans {box}");
        }
    }

    [Fact]
    public async Task Render_KeepsOutlinesAndArtwork_AndWritesInsideBubbles()
    {
        var pipeline = new TranslationPipeline(
            new ContourBubbleDetector(), new NoOcr(), new ManualTranslator(), new OpenCvTextEraser(), new TextRenderer());
        var doc = pipeline.Analyze(PagePath);
        Assert.Equal(4, doc.Bubbles.Count);
        await Task.CompletedTask;

        foreach (var b in doc.Bubbles)
        {
            b.TranslatedText = "Ça s'annonce vraiment mal pour le maître Zhang, tu ne trouves pas ?";
            b.Validated = true;
        }
        var output = Path.Combine(Directory.CreateTempSubdirectory("autotrad").FullName, "out.png");
        pipeline.RenderToFile(doc, output);

        using var before = Cv2.ImRead(PagePath);
        using var after = Cv2.ImRead(output);

        // Tout ce qui est hors des intérieurs de bulles (contours, dessin, marges) est strictement inchangé.
        using var changeable = new Mat(before.Size(), MatType.CV_8UC1, Scalar.All(0));
        foreach (var b in doc.Bubbles)
        {
            using var shape = BubbleShape.Analyze(before, b.Bounds);
            using var roi = new Mat(changeable, new Rect(shape.Bounds.X, shape.Bounds.Y, shape.Bounds.Width, shape.Bounds.Height));
            Cv2.BitwiseOr(roi, shape.Interior, roi);
        }
        using var diff = new Mat();
        Cv2.Absdiff(before, after, diff);
        using var diffGray = diff.CvtColor(ColorConversionCodes.BGR2GRAY).Threshold(8, 255, ThresholdTypes.Binary);
        using var outside = new Mat();
        Cv2.BitwiseNot(changeable, outside);
        Cv2.BitwiseAnd(diffGray, outside, diffGray);
        Assert.True(Cv2.CountNonZero(diffGray) < 30, $"{Cv2.CountNonZero(diffGray)} pixels modifiés hors des bulles");
    }

    [Fact]
    public void Layout_StaysInsideTheBubbleShape()
    {
        using var page = Cv2.ImRead(PagePath);
        using var renderer = new TextRenderer();
        foreach (var box in Expected)
        {
            using var shape = BubbleShape.Analyze(page, box.Inflate(3, 3));
            var layout = renderer.Layout("Personne ne peut battre un transcendant comme lui, c'est impossible !", box, shape);
            Assert.False(layout.Overflows);
            foreach (var line in layout.Lines)
            {
                var span = shape.HorizontalSpan(line.Baseline - layout.FontSize * 0.7f, line.Baseline);
                Assert.NotNull(span);
                Assert.True(line.X >= span!.Value.Left - 1 && line.X + line.Width <= span.Value.Right + 1, $"ligne « {line.Text} » hors de la bulle {box}");
            }
        }
    }

    private sealed class NoOcr : IOcrEngine
    {
        public string Recognize(Mat crop, Mat? textMask = null) => "TEXT";
    }
}

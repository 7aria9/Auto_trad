using AutoTrad.Core.Detection;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;
using OpenCvSharp;

namespace AutoTrad.Core.Tests;

/// <summary>Plusieurs images traitées comme une seule (bulle coupée entre deux images).</summary>
public class StitchTests
{
    private static readonly string PagePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "webtoon-page.png");

    private sealed class Ocr : IOcrEngine
    {
        public string Recognize(Mat crop, Mat? textMask = null) => "HELLO THERE";
    }

    /// <summary>Coupe la page de test en deux images, au milieu d'une bulle.</summary>
    private static (string Dir, string Top, string Bottom, int Cut, PageDocument Whole) SplitThroughABubble()
    {
        using var pipeline = new TranslationPipeline(new ContourBubbleDetector(), new Ocr(), new ManualTranslator(), new OpenCvTextEraser(), new TextRenderer());
        var whole = pipeline.Analyze(PagePath);
        var bubble = whole.Bubbles.OrderByDescending(b => b.Bounds.Height).First();
        var cut = bubble.Bounds.Y + bubble.Bounds.Height / 2;

        var dir = Directory.CreateTempSubdirectory("autotrad-stitch").FullName;
        using var image = Cv2.ImRead(PagePath);
        using var top = new Mat(image, new Rect(0, 0, image.Width, cut));
        using var bottom = new Mat(image, new Rect(0, cut, image.Width, image.Height - cut));
        var topPath = Path.Combine(dir, "01.png");
        var bottomPath = Path.Combine(dir, "02.png");
        Cv2.ImWrite(topPath, top);
        Cv2.ImWrite(bottomPath, bottom);
        return (dir, topPath, bottomPath, cut, whole);
    }

    [Fact]
    public void Une_bulle_coupee_entre_deux_images_est_detectee_en_entier_puis_recoupee_a_l_export()
    {
        var (dir, top, bottom, cut, whole) = SplitThroughABubble();
        try
        {
            using var pipeline = new TranslationPipeline(new ContourBubbleDetector(), new Ocr(), new ManualTranslator(), new OpenCvTextEraser(), new TextRenderer());

            // Image par image : la bulle coupée n'est pas trouvée en entier.
            var separate = new[] { pipeline.Analyze(top), pipeline.Analyze(bottom) };
            Assert.DoesNotContain(separate[0].Bubbles, b => b.Bounds.Bottom > cut - 2 && b.Bounds.Height > 150);

            // Bout à bout : mêmes bulles que sur la page entière.
            var merged = PageStitcher.Stitch([top, bottom], Path.Combine(dir, "fusion.png"));
            Assert.Equal(whole.Height, merged.Height);
            var page = pipeline.Analyze(merged.ImagePath);
            page.Parts = merged.Parts;
            Assert.Equal(whole.Bubbles.Count, page.Bubbles.Count);
            Assert.Contains(page.Bubbles, b => b.Bounds.Y < cut && b.Bounds.Bottom > cut);

            foreach (var b in page.Bubbles) { b.TranslatedText = "SALUT"; b.Validated = true; }
            var output = Path.Combine(dir, "sortie");
            var files = pipeline.Export(page, output);
            Assert.Equal(["01.png", "02.png"], files.Select(Path.GetFileName));
            using var outTop = Cv2.ImRead(files[0]);
            using var outBottom = Cv2.ImRead(files[1]);
            Assert.Equal(cut, outTop.Height);
            Assert.Equal(whole.Height - cut, outBottom.Height);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Les_images_de_largeur_differente_sont_mises_a_la_meme_largeur_puis_rendues_a_leur_taille()
    {
        var dir = Directory.CreateTempSubdirectory("autotrad-stitch").FullName;
        try
        {
            var paths = new[] { (720, 500), (720, 400), (360, 300) }.Select((s, i) =>
            {
                var p = Path.Combine(dir, $"{i + 1:00}.png");
                using var m = new Mat(s.Item2, s.Item1, MatType.CV_8UC3, Scalar.All(255));
                Cv2.ImWrite(p, m);
                return p;
            }).ToList();

            var merged = PageStitcher.Stitch(paths, Path.Combine(dir, "fusion.png"));
            Assert.Equal(720, merged.Width);
            Assert.Equal(500 + 400 + 600, merged.Height);
            Assert.Equal([0, 500, 900], merged.Parts!.Select(p => p.Y));

            var split = PageStitcher.Split(merged, File.ReadAllBytes(merged.ImagePath)).ToList();
            using var last = Cv2.ImDecode(split[2].Data, ImreadModes.Color);
            Assert.Equal((360, 300), (last.Width, last.Height));

            // Le projet garde les images d'origine.
            var project = Path.Combine(dir, "projet.json");
            PageDocument.SaveProject(project, [merged]);
            Assert.Equal(3, PageDocument.LoadProject(project)[0].Parts!.Count);
        }
        finally { Directory.Delete(dir, true); }
    }
}

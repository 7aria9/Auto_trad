using AutoTrad.Core.Analysis;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Pipeline;
using OpenCvSharp;
using SkiaSharp;
using Xunit.Abstractions;

namespace AutoTrad.Core.Tests;

/// <summary>Effacement par LaMa : titre sur un fond dessiné, image très haute, cadre pivoté.</summary>
[Collection("FreeTextPage")] // image de test partagée avec FreeTextTests
public class LamaTests(ITestOutputHelper output)
{
    private static string? ModelPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var model = Path.Combine(dir.FullName, "models", "lama", LamaTextEraser.ModelFile);
            if (File.Exists(Path.Combine(dir.FullName, "AutoTrad.sln"))) return File.Exists(model) ? model : null;
        }
        return null;
    }

    private static LamaTextEraser? Lama() => ModelPath() is { } m ? new LamaTextEraser(m) : null;

    /// <summary>Écart moyen au fond d'origine, sur les pixels qui portaient le titre.</summary>
    private static double ErrorOnLetters(Mat erased, Mat withText, Mat background, Rect area)
    {
        using var a = new Mat(erased, area);
        using var t = new Mat(withText, area);
        using var bg = new Mat(background, area);
        using var textDiff = new Mat();
        Cv2.Absdiff(t, bg, textDiff);
        using var letters = textDiff.CvtColor(ColorConversionCodes.BGR2GRAY).Threshold(25, 255, ThresholdTypes.Binary);
        using var diff = new Mat();
        Cv2.Absdiff(a, bg, diff);
        var mean = Cv2.Mean(diff, letters);
        return (mean.Val0 + mean.Val1 + mean.Val2) / 3;
    }

    [Fact]
    public void Lama_redessine_le_fond_sous_un_titre_mieux_qu_OpenCV()
    {
        using var lama = Lama();
        if (lama is null) return; // modèle absent (lancer tools/telecharger-modeles.ps1)
        using var page = Cv2.ImRead(FreeTextTests.MakePage());
        using var background = Cv2.ImRead(FreeTextTests.MakePage(withTitle: false));
        var area = new Rect(FreeTextTests.Title.X, FreeTextTests.Title.Y, FreeTextTests.Title.Width, FreeTextTests.Title.Height);

        using var byLama = page.Clone();
        using (var shape = BubbleShape.AnalyzeFree(byLama, FreeTextTests.Title, null)) lama.Erase(byLama, shape);
        using var byOpenCv = page.Clone();
        using (var shape = BubbleShape.AnalyzeFree(byOpenCv, FreeTextTests.Title, null)) new OpenCvTextEraser().Erase(byOpenCv, shape);

        var lamaError = ErrorOnLetters(byLama, page, background, area);
        var openCvError = ErrorOnLetters(byOpenCv, page, background, area);
        output.WriteLine($"écart LaMa {lamaError:0.0}, OpenCV {openCvError:0.0}");
        byLama.SaveImage(Path.Combine(Path.GetTempPath(), "autotrad-lama-titre.png"));
        byOpenCv.SaveImage(Path.Combine(Path.GetTempPath(), "autotrad-opencv-titre.png"));
        Assert.True(lamaError < 16, $"LaMa : écart {lamaError:0.0}");
        Assert.True(lamaError < openCvError, $"LaMa {lamaError:0.0} / OpenCV {openCvError:0.0}");

        // Hors de la vignette de travail, rien n'a bougé.
        using var far = new Mat(byLama, new Rect(0, 0, 800, 20));
        using var farOrig = new Mat(page, new Rect(0, 0, 800, 20));
        using var d = new Mat();
        Cv2.Absdiff(far, farOrig, d);
        Assert.Equal(0, Cv2.CountNonZero(d.CvtColor(ColorConversionCodes.BGR2GRAY)));
    }

    [Fact]
    public void Lama_travaille_localement_sur_une_image_de_plus_de_32767_px()
    {
        using var lama = Lama();
        if (lama is null) return;
        using var page = Cv2.ImRead(FreeTextTests.MakePage());
        using var background = Cv2.ImRead(FreeTextTests.MakePage(withTitle: false));
        const int tiles = 48; // 48 × 700 = 33 600 px
        using var tall = new Mat(700 * tiles, 800, MatType.CV_8UC3);
        for (var i = 0; i < tiles; i++)
            using (var dst = new Mat(tall, new Rect(0, 700 * i, 800, 700))) (i == tiles - 1 ? page : background).CopyTo(dst);
        var y0 = 700 * (tiles - 1);
        var title = FreeTextTests.Title with { Y = FreeTextTests.Title.Y + y0 };

        using (var shape = BubbleShape.AnalyzeFree(tall, title, null)) lama.Erase(tall, shape);

        using var last = new Mat(tall, new Rect(0, y0, 800, 700));
        var area = new Rect(FreeTextTests.Title.X, FreeTextTests.Title.Y, FreeTextTests.Title.Width, FreeTextTests.Title.Height);
        var error = ErrorOnLetters(last, page, background, area);
        output.WriteLine($"écart {error:0.0}");
        Assert.True(error < 16, $"écart {error:0.0}");
    }

    [Fact]
    public void Lama_efface_un_titre_penche_dans_un_cadre_pivote()
    {
        using var lama = Lama();
        if (lama is null) return;
        const float angle = 20;
        var bgPath = FreeTextTests.MakePage(withTitle: false);
        using var background = Cv2.ImRead(bgPath);
        // Même fond, titre penché de 20° autour du centre (400, 375).
        using var bmp = SKBitmap.Decode(bgPath);
        using (var c = new SKCanvas(bmp))
        {
            c.RotateDegrees(angle, 400, 375);
            using var tf = SKTypeface.FromFile(Path.Combine(AppContext.BaseDirectory, "fonts", "ComicNeue-Bold.otf"));
            using var stroke = new SKPaint { Typeface = tf, TextSize = 90, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 10, Color = new SKColor(40, 20, 90) };
            using var fill = new SKPaint { Typeface = tf, TextSize = 90, IsAntialias = true, Color = new SKColor(250, 250, 255) };
            var x = 400 - fill.MeasureText("SWOOSH!") / 2;
            c.DrawText("SWOOSH!", x, 405, stroke);
            c.DrawText("SWOOSH!", x, 405, fill);
        }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        using var page = Cv2.ImDecode(data.ToArray(), ImreadModes.Color);
        using var erased = page.Clone();

        var frame = new Box(130, 305, 540, 140);
        using (var patch = RotatedPatch.Extract(erased, frame, angle))
        {
            using (var shape = BubbleShape.AnalyzeFree(patch.Image, patch.Local, null)) lama.Erase(patch.Image, shape);
            patch.PasteChanges(erased);
        }
        erased.SaveImage(Path.Combine(Path.GetTempPath(), "autotrad-lama-pivote.png"));

        var bbox = RotatedPatch.BoundingBox(frame, angle);
        var area = new Rect(bbox.X, bbox.Y, bbox.Width, bbox.Height);
        var error = ErrorOnLetters(erased, page, background, area);
        output.WriteLine($"écart {error:0.0}");
        Assert.True(error < 20, $"écart {error:0.0}");
    }

    [Fact]
    public void Vignettes_de_512_px_dans_l_image_et_cases_qui_couvrent_les_lettres()
    {
        var small = new Rect(10, 33_000, 100, 40);
        Assert.Equal([small], LamaTextEraser.Cells(small).ToList());
        var w = LamaTextEraser.Window(small, 800, 33_600);
        Assert.Equal(new Rect(0, 32_764, 512, 512), w);   // ramenée dans l'image à gauche
        Assert.True(w.Contains(small.TopLeft) && w.Contains(new Point(small.Right - 1, small.Bottom - 1)));

        // Grand titre : des cases de 320 px qui couvrent toute la zone, chacune au centre de sa vignette.
        var big = new Rect(100, 100, 900, 300);
        var cells = LamaTextEraser.Cells(big).ToList();
        Assert.Equal(3, cells.Count);
        Assert.Equal(big.Width * big.Height, cells.Sum(c => c.Width * c.Height));
        foreach (var c in cells)
        {
            var win = LamaTextEraser.Window(c, 1200, 5000);
            Assert.Equal(512, win.Width);
            Assert.True(win.X >= 0 && win.Right <= 1200);
            Assert.True(win.Contains(c.TopLeft) && win.Contains(new Point(c.Right - 1, c.Bottom - 1)));
        }

        // Image plus petite que la vignette.
        Assert.Equal(new Rect(0, 0, 300, 200), LamaTextEraser.Window(new Rect(50, 50, 100, 50), 300, 200));
    }

    [Fact]
    public void LaMa_par_defaut_et_OpenCV_si_le_modele_manque()
    {
        var s = new AppSettings { BaseDirectory = Path.GetTempPath(), LamaModelPath = "dossier-absent" };
        Assert.Equal("lama", s.Eraser);
        Assert.IsType<OpenCvTextEraser>(PipelineFactory.CreateEraser(s));
        if (ModelPath() is { } model)
        {
            s.LamaModelPath = Path.GetDirectoryName(model)!;
            using var eraser = PipelineFactory.CreateEraser(s) as IDisposable;
            Assert.IsType<LamaTextEraser>(eraser);
            s.Eraser = "opencv";
            Assert.IsType<OpenCvTextEraser>(PipelineFactory.CreateEraser(s));
        }
    }
}

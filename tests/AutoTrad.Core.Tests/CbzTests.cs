using System.IO.Compression;
using AutoTrad.Core.Detection;
using AutoTrad.Core.Inpainting;
using AutoTrad.Core.Models;
using AutoTrad.Core.Ocr;
using AutoTrad.Core.Pipeline;
using AutoTrad.Core.Rendering;
using AutoTrad.Core.Translation;
using OpenCvSharp;

namespace AutoTrad.Core.Tests;

/// <summary>Chapitres .cbz : ouverture fusionnée, export en .cbz traduit.</summary>
public class CbzTests
{
    private static readonly string PagePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "webtoon-page.png");

    private sealed class Ocr : IOcrEngine
    {
        public string Recognize(Mat crop, Mat? textMask = null) => "HELLO THERE";
    }

    /// <summary>Archive de test : la page coupée en 3 (JPEG, PNG, JPEG), rangée dans le désordre, plus du bruit.</summary>
    private static (string Dir, string Cbz, int[] Heights) MakeCbz()
    {
        var dir = Directory.CreateTempSubdirectory("autotrad-cbz").FullName;
        using var image = Cv2.ImRead(PagePath);
        var cuts = new[] { 0, image.Height / 3, 2 * image.Height / 3, image.Height };
        var names = new[] { "chap/2.jpg", "chap/10.png", "chap/11.jpg" }; // ordre naturel : 2, 10, 11
        var cbz = Path.Combine(dir, "Chapitre 1.cbz");
        using (var zip = ZipFile.Open(cbz, ZipArchiveMode.Create))
        {
            foreach (var i in new[] { 2, 0, 1 })
            {
                using var slice = new Mat(image, new Rect(0, cuts[i], image.Width, cuts[i + 1] - cuts[i]));
                using var s = zip.CreateEntry(names[i]).Open();
                s.Write(slice.ImEncode(Path.GetExtension(names[i])));
            }
            using (var w = new StreamWriter(zip.CreateEntry("ComicInfo.xml").Open())) w.Write("<ComicInfo/>");
            using (var s = zip.CreateEntry("__MACOSX/chap/._2.jpg").Open()) s.Write(new byte[] { 1, 2, 3 });
        }
        return (dir, cbz, [cuts[1] - cuts[0], cuts[2] - cuts[1], cuts[3] - cuts[2]]);
    }

    [Fact]
    public void Un_cbz_est_ouvert_comme_une_seule_image_dans_l_ordre_naturel()
    {
        var (dir, cbz, heights) = MakeCbz();
        try
        {
            var page = CbzArchive.Open(cbz, Path.Combine(dir, "work"));
            Assert.Equal(Path.GetFullPath(cbz), page.SourceArchive);
            Assert.Equal(["chap/2.jpg", "chap/10.png", "chap/11.jpg"], page.Parts!.Select(p => p.EntryName));
            Assert.Equal(heights, page.Parts!.Select(p => p.Height));
            Assert.Equal(heights.Sum(), page.Height);
            Assert.True(File.Exists(page.ImagePath));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void L_export_d_un_cbz_produit_un_cbz_traduit_avec_les_memes_images()
    {
        var (dir, cbz, heights) = MakeCbz();
        try
        {
            using var pipeline = new TranslationPipeline(new ContourBubbleDetector(), new Ocr(), new ManualTranslator(), new OpenCvTextEraser(), new TextRenderer());
            var opened = CbzArchive.Open(cbz, Path.Combine(dir, "work"));
            var page = pipeline.Analyze(opened.ImagePath);
            page.Parts = opened.Parts;
            page.SourceArchive = opened.SourceArchive;
            Assert.NotEmpty(page.Bubbles);
            foreach (var b in page.Bubbles) { b.TranslatedText = "SALUT"; b.Validated = true; }

            var written = pipeline.Export(page, Path.Combine(dir, "out"));
            var output = Assert.Single(written);
            Assert.Equal("Chapitre 1_FR.cbz", Path.GetFileName(output));

            using var zip = ZipFile.OpenRead(output);
            Assert.Equal(["chap/2.jpg", "chap/10.png", "chap/11.jpg"], zip.Entries.Select(e => e.FullName));
            for (var i = 0; i < 3; i++)
            {
                using var s = zip.Entries[i].Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                var bytes = ms.ToArray();
                // Format d'origine conservé (JPEG : FF D8, PNG : 89 50).
                Assert.Equal(zip.Entries[i].Name.EndsWith(".jpg") ? 0xFF : 0x89, bytes[0]);
                using var img = Cv2.ImDecode(bytes, ImreadModes.Color);
                Assert.Equal(heights[i], img.Height);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}

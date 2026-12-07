using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Pipeline;

/// <summary>
/// Met plusieurs images bout à bout (l'une sous l'autre, dans l'ordre) pour les traiter comme une seule
/// longue page : une bulle coupée entre deux images est alors détectée et traduite d'un seul tenant.
/// À l'export, l'image traduite est recoupée aux mêmes endroits, avec les noms d'origine.
/// </summary>
public static class PageStitcher
{
    /// <summary>Assemble les images et écrit le résultat (PNG). Retourne la page fusionnée, non analysée.</summary>
    public static PageDocument Stitch(IReadOnlyList<string> paths, string outputPath)
    {
        if (paths.Count == 0) throw new ArgumentException("Aucune image à assembler.", nameof(paths));
        var images = new List<Mat>();
        try
        {
            foreach (var p in paths) images.Add(Cv2.ImDecode(File.ReadAllBytes(p), ImreadModes.Color));
            // Largeur commune : la plus fréquente (les pages d'un chapitre ont presque toujours la même).
            var width = images.GroupBy(i => i.Width).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().Key;

            var parts = new List<PagePart>();
            var scaledList = new List<Mat>();
            var y = 0;
            for (var i = 0; i < images.Count; i++)
            {
                var img = images[i];
                var scaled = img.Width == width
                    ? img.Clone()
                    : img.Resize(new Size(width, Math.Max(1, (int)Math.Round(img.Height * (double)width / img.Width))), 0, 0, InterpolationFlags.Area);
                scaledList.Add(scaled);
                parts.Add(new PagePart
                {
                    ImagePath = Path.GetFullPath(paths[i]), Y = y, Height = scaled.Height,
                    OriginalWidth = img.Width, OriginalHeight = img.Height,
                });
                y += scaled.Height;
            }

            using var merged = new Mat();
            Cv2.VConcat(scaledList.ToArray(), merged);
            foreach (var m in scaledList) m.Dispose();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
            File.WriteAllBytes(outputPath, merged.ImEncode(".png"));
            return new PageDocument { ImagePath = Path.GetFullPath(outputPath), Width = width, Height = y, Parts = parts };
        }
        finally
        {
            foreach (var i in images) i.Dispose();
        }
    }

    /// <summary>Nom de fichier parlant pour une fusion : « 01 → 12 (12 images) ».</summary>
    public static string DefaultName(IReadOnlyList<string> paths) =>
        $"{Path.GetFileNameWithoutExtension(paths[0])}-{Path.GetFileNameWithoutExtension(paths[^1])}_fusion.png";

    /// <summary>
    /// Recoupe une image fusionnée (déjà traduite) en images aux dimensions et noms d'origine.
    /// En PNG, ou avec <paramref name="keepFormat"/> dans le format de chaque image d'origine (JPEG, WebP…).
    /// </summary>
    public static IEnumerable<(PagePart Part, byte[] Data)> Split(PageDocument page, byte[] mergedPng, bool keepFormat = false)
    {
        if (page.Parts is not { Count: > 0 } parts) yield break;
        using var merged = Cv2.ImDecode(mergedPng, ImreadModes.Color);
        foreach (var part in parts)
        {
            var top = Math.Clamp(part.Y, 0, merged.Height);
            var height = Math.Clamp(part.Height, 0, merged.Height - top);
            if (height <= 0) continue;
            using var slice = new Mat(merged, new Rect(0, top, merged.Width, height));
            using var restored = slice.Width == part.OriginalWidth && slice.Height == part.OriginalHeight
                ? slice.Clone()
                : slice.Resize(new Size(part.OriginalWidth, part.OriginalHeight), 0, 0, InterpolationFlags.Cubic);
            yield return (part, Encode(restored, keepFormat ? Path.GetExtension(part.EntryName ?? part.ImagePath) : ".png"));
        }
    }

    private static byte[] Encode(Mat image, string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => image.ImEncode(".jpg", new ImageEncodingParam(ImwriteFlags.JpegQuality, 95)),
        ".webp" => image.ImEncode(".webp", new ImageEncodingParam(ImwriteFlags.WebPQuality, 95)),
        ".bmp" => image.ImEncode(".bmp"),
        _ => image.ImEncode(".png"),
    };
}

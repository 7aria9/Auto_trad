using System.IO.Compression;
using AutoTrad.Core.Models;

namespace AutoTrad.Core.Pipeline;

/// <summary>
/// Fichiers .cbz (archive zip contenant les images d'un chapitre). À l'ouverture, toutes les images sont
/// extraites puis mises bout à bout en une seule page ; à l'export, un .cbz traduit est recréé avec les
/// mêmes noms d'images, dans le même ordre.
/// </summary>
public static class CbzArchive
{
    public const string Extension = ".cbz";

    public static bool IsArchive(string path) =>
        string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Extrait les images de l'archive dans <paramref name="folder"/>, triées dans l'ordre naturel de leur chemin.
    /// Retourne les fichiers extraits avec le nom de leur entrée dans l'archive.
    /// </summary>
    public static List<(string File, string EntryName)> Extract(string cbzPath, string folder)
    {
        using var zip = ZipFile.OpenRead(cbzPath);
        var entries = zip.Entries
            .Where(e => e.Length > 0 && !string.IsNullOrEmpty(e.Name))
            .Where(e => TranslationPipeline.ImageExtensions.Contains(Path.GetExtension(e.Name).ToLowerInvariant()))
            .Where(e => !e.FullName.Replace('\\', '/').Split('/').Any(p => p.StartsWith("__MACOSX") || p.StartsWith('.')))
            .OrderBy(e => TranslationPipeline.NaturalKey(e.FullName.Replace('\\', '/')), StringComparer.Ordinal)
            .ToList();
        if (entries.Count == 0) throw new InvalidDataException($"Aucune image dans {Path.GetFileName(cbzPath)}.");

        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        var result = new List<(string, string)>();
        for (var i = 0; i < entries.Count; i++)
        {
            // Préfixe numéroté : garde l'ordre et évite les collisions entre sous-dossiers de l'archive.
            var file = Path.Combine(folder, $"{i + 1:D4}_{Path.GetFileName(entries[i].Name)}");
            entries[i].ExtractToFile(file, overwrite: true);
            result.Add((file, entries[i].FullName.Replace('\\', '/')));
        }
        return result;
    }

    /// <summary>Extrait et assemble toutes les images de l'archive en une seule page (non analysée).</summary>
    public static PageDocument Open(string cbzPath, string workFolder)
    {
        var name = Path.GetFileNameWithoutExtension(cbzPath);
        var images = Extract(cbzPath, Path.Combine(workFolder, name));
        var page = PageStitcher.Stitch(images.Select(i => i.File).ToList(), Path.Combine(workFolder, name + "_fusion.png"));
        for (var i = 0; i < images.Count; i++) page.Parts![i].EntryName = images[i].EntryName;
        page.SourceArchive = Path.GetFullPath(cbzPath);
        return page;
    }

    /// <summary>Nom du .cbz traduit : « Chapitre 12_FR.cbz ».</summary>
    public static string TranslatedName(string cbzPath, string suffix = "_FR") =>
        Path.GetFileNameWithoutExtension(cbzPath) + suffix + Extension;

    /// <summary>Écrit un .cbz avec les images données (nom d'entrée, contenu), dans l'ordre.</summary>
    public static void Write(string cbzPath, IEnumerable<(string EntryName, byte[] Data)> images)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cbzPath))!);
        var temp = cbzPath + ".tmp";
        using (var stream = File.Create(temp))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var (entryName, data) in images)
            {
                // Les images sont déjà compressées : les stocker telles quelles.
                var entry = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
                using var s = entry.Open();
                s.Write(data);
            }
        }
        File.Move(temp, cbzPath, overwrite: true);
    }
}

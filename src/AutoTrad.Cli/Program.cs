using AutoTrad.Core.Models;
using AutoTrad.Core.Pipeline;

// Ligne de commande pour le traitement par lot. La relecture se fait dans l'appli de bureau,
// ou en éditant le fichier projet JSON (champ "Validated").
const string Usage = """
    Usage :
      autotrad analyze   <images|dossiers...> [-p projet.json]  Détecte les bulles et lit le texte (gratuit), enregistre le projet.
      autotrad translate [-p projet.json] [--force]             Traduit les bulles sans traduction (--force : toutes).
      autotrad render    [-p projet.json] [-o sortie] [--all]   Réinsère les traductions validées (--all : toutes).
      autotrad run       <images|dossiers...> [-o sortie]        Tout en une fois, sans relecture.

    Options communes :
      --translator claude|deepl|ollama|manual   (défaut : réglages)
      --target FR                               langue cible
      --settings chemin/autotrad.settings.json
      --fusion                                  analyze/run : met les images bout à bout et les traite comme une seule
                                                (bulles à cheval entre deux images) ; l'export les recoupe.

    Un fichier .cbz (zip d'images) est toujours assemblé en une seule image, et l'export produit un .cbz traduit
    (« nom_FR.cbz », mêmes noms d'images, même ordre).
    """;

if (args.Length == 0 || args[0] is "-h" or "--help") { Console.WriteLine(Usage); return 0; }

var command = args[0];
var inputs = new List<string>();
string project = "projet.json", output = "sortie";
string? translator = null, target = null, settingsPath = null;
var all = false;
var force = false;
var fusion = false;
for (var i = 1; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-p" or "--project": project = args[++i]; break;
        case "-o" or "--output": output = args[++i]; break;
        case "--translator": translator = args[++i]; break;
        case "--target": target = args[++i]; break;
        case "--settings": settingsPath = args[++i]; break;
        case "--all": all = true; break;
        case "--force": force = true; break;
        case "--fusion": fusion = true; break;
        default: inputs.Add(args[i]); break;
    }
}

var settings = AppSettings.Load(settingsPath);
if (translator is not null) settings.Translator = translator;
if (target is not null) settings.Translation.TargetLanguage = target;

try
{
    using var pipeline = PipelineFactory.Create(settings);
    switch (command)
    {
        case "analyze":
        {
            var pages = AnalyzeAll(pipeline, inputs, fusion);
            PageDocument.SaveProject(project, pages);
            Console.WriteLine($"Projet enregistré : {Path.GetFullPath(project)} — vérifiez-le puis lancez « autotrad translate ».");
            return 0;
        }
        case "translate":
        {
            var pages = PageDocument.LoadProject(project);
            await TranslateAll(pipeline, pages, settings, onlyMissing: !force);
            PageDocument.SaveProject(project, pages);
            Console.WriteLine($"Projet enregistré : {Path.GetFullPath(project)} — validez les bulles puis lancez « autotrad render ».");
            return 0;
        }
        case "render":
        {
            var pages = PageDocument.LoadProject(project);
            foreach (var page in pages) RenderPage(pipeline, page, output, onlyValidated: !all);
            return 0;
        }
        case "run":
        {
            var pages = AnalyzeAll(pipeline, inputs, fusion);
            await TranslateAll(pipeline, pages, settings, onlyMissing: false);
            foreach (var page in pages) RenderPage(pipeline, page, output, onlyValidated: false);
            return 0;
        }
        default:
            Console.Error.WriteLine($"Commande inconnue : {command}\n\n{Usage}");
            return 1;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Erreur : {ex.GetBaseException().Message}");
    return 1;
}

static List<PageDocument> AnalyzeAll(TranslationPipeline pipeline, List<string> inputs, bool fusion)
{
    var pages = new List<PageDocument>();
    // Un .cbz est toujours assemblé en une seule image, exporté ensuite en .cbz traduit.
    foreach (var cbz in inputs.Where(CbzArchive.IsArchive))
    {
        var opened = CbzArchive.Open(cbz, Path.Combine(AppSettings.UserDirectory, "cbz"));
        var page = pipeline.Analyze(opened.ImagePath);
        page.Parts = opened.Parts;
        page.SourceArchive = opened.SourceArchive;
        Console.WriteLine($"{Path.GetFileName(cbz)} : {opened.Parts!.Count} images, {page.Bubbles.Count} bulle(s)");
        foreach (var b in page.Bubbles) Console.WriteLine($"  [{b.Index}] {b.SourceText}");
        pages.Add(page);
    }
    inputs = inputs.Where(i => !CbzArchive.IsArchive(i)).ToList();
    if (inputs.Count == 0)
        return pages.Count > 0 ? pages : throw new ArgumentException("Aucune image en entrée.");

    var files = TranslationPipeline.ExpandInputs(inputs);
    if (files.Count == 0) throw new ArgumentException("Aucune image en entrée.");
    List<PagePart>? parts = null;
    if (fusion && files.Count > 1)
    {
        var merged = PageStitcher.Stitch(files, Path.Combine(AppSettings.UserDirectory, "fusions", PageStitcher.DefaultName(files)));
        Console.WriteLine($"{files.Count} images assemblées : {merged.Width} × {merged.Height} px");
        files = [merged.ImagePath];
        parts = merged.Parts;
    }
    foreach (var file in files)
    {
        var page = pipeline.Analyze(file);
        page.Parts = parts;
        Console.WriteLine($"{Path.GetFileName(file)} : {page.Bubbles.Count} bulle(s)");
        foreach (var b in page.Bubbles) Console.WriteLine($"  [{b.Index}] {b.SourceText}");
        pages.Add(page);
    }
    return pages;
}

static async Task TranslateAll(TranslationPipeline pipeline, List<PageDocument> pages, AppSettings settings, bool onlyMissing)
{
    foreach (var page in pages)
    {
        if (onlyMissing && !TranslationPipeline.NeedsTranslation(page)) continue;
        await pipeline.TranslateAsync(page, settings.Translation, onlyMissing: onlyMissing);
        Console.WriteLine($"{Path.GetFileName(page.ImagePath)} :");
        foreach (var b in page.Bubbles) Console.WriteLine($"  [{b.Index}] {b.SourceText}\n      → {b.TranslatedText}");
    }
}

static void RenderPage(TranslationPipeline pipeline, PageDocument page, string output, bool onlyValidated)
{
    foreach (var path in pipeline.Export(page, output, onlyValidated)) Console.WriteLine($"→ {path}");
}

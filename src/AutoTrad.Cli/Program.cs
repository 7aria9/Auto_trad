using AutoTrad.Core.Models;
using AutoTrad.Core.Pipeline;

// Ligne de commande pour le traitement par lot. La relecture se fait dans l'appli de bureau,
// ou en éditant le fichier projet JSON (champ "Validated").
const string Usage = """
    Usage :
      autotrad analyze <images|dossiers...> [-p projet.json]   Détecte, lit (OCR) et traduit, puis enregistre le projet à relire.
      autotrad render  [-p projet.json] [-o sortie] [--all]     Réinsère les traductions validées (--all : toutes).
      autotrad run     <images|dossiers...> [-o sortie]          Tout en une fois, sans relecture.

    Options communes :
      --translator claude|deepl|ollama|manual   (défaut : réglages)
      --target FR                               langue cible
      --settings chemin/autotrad.settings.json
    """;

if (args.Length == 0 || args[0] is "-h" or "--help") { Console.WriteLine(Usage); return 0; }

var command = args[0];
var inputs = new List<string>();
string project = "projet.json", output = "sortie";
string? translator = null, target = null, settingsPath = null;
var all = false;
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
            var pages = await AnalyzeAll(pipeline, inputs, settings);
            PageDocument.SaveProject(project, pages);
            Console.WriteLine($"Projet enregistré : {Path.GetFullPath(project)} — relisez-le puis lancez « autotrad render ».");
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
            var pages = await AnalyzeAll(pipeline, inputs, settings);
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

static async Task<List<PageDocument>> AnalyzeAll(TranslationPipeline pipeline, List<string> inputs, AppSettings settings)
{
    var files = TranslationPipeline.ExpandInputs(inputs);
    if (files.Count == 0) throw new ArgumentException("Aucune image en entrée.");
    var pages = new List<PageDocument>();
    foreach (var file in files)
    {
        Console.Write($"{Path.GetFileName(file)} : ");
        var page = pipeline.Analyze(file);
        Console.Write($"{page.Bubbles.Count} bulle(s)");
        await pipeline.TranslateAsync(page, settings.Translation);
        Console.WriteLine(" traduites.");
        foreach (var b in page.Bubbles) Console.WriteLine($"  [{b.Index}] {b.SourceText}\n      → {b.TranslatedText}");
        pages.Add(page);
    }
    return pages;
}

static void RenderPage(TranslationPipeline pipeline, PageDocument page, string output, bool onlyValidated)
{
    var path = Path.Combine(output, Path.GetFileNameWithoutExtension(page.ImagePath) + ".png");
    pipeline.RenderToFile(page, path, onlyValidated);
    Console.WriteLine($"→ {path}");
}

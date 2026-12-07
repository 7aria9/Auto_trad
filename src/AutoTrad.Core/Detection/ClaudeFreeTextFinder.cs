using System.Text.Json;
using System.Text.RegularExpressions;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Detection;

/// <summary>
/// Trouve les textes anglais hors bulles (titres, noms de techniques, narration, panneaux) avec Claude (vision).
/// Une requête par page : c'est payant, donc seulement si l'option est activée. Les cadres rendus sont
/// approximatifs : ils sont agrandis un peu, puis la lecture locale isole les lettres.
/// </summary>
public sealed partial class ClaudeFreeTextFinder(string apiKey, string model = "claude-opus-5-5") : IFreeTextFinder
{
    private const string Prompt =
        "This is one page of an English manhwa/webtoon. Find every piece of ENGLISH text that is NOT inside a " +
        "speech bubble or thought bubble: titles, technique or attack names, narration boxes drawn on the art, " +
        "signs, captions, stylized words. Ignore speech bubbles, sound effects written in Chinese/Korean/Japanese, " +
        "watermarks and scanlation credits. For each one give a tight bounding box covering all its lines, " +
        "in coordinates normalized to 0-1000 (x0 y0 x1 y1, origin top-left). " +
        "Answer only with JSON: [{\"text\": \"...\", \"box\": [x0, y0, x1, y1]}]. Answer [] if there is none.";

    private readonly AnthropicClient _client = new() { ApiKey = apiKey };

    /// <summary>Côté le plus long de l'image envoyée (px).</summary>
    public int MaxImageSide { get; init; } = 1568;

    public IReadOnlyList<Box> Find(Mat page) => FindAsync(page).GetAwaiter().GetResult();

    public async Task<IReadOnlyList<Box>> FindAsync(Mat page, CancellationToken ct = default)
    {
        var scale = Math.Min(1.0, MaxImageSide / (double)Math.Max(page.Width, page.Height));
        using var image = scale < 1 ? page.Resize(new Size(), scale, scale, InterpolationFlags.Area) : page.Clone();
        var data = Convert.ToBase64String(image.ImEncode(".jpg", new ImageEncodingParam(ImwriteFlags.JpegQuality, 90)));

        var response = await _client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = model,
            MaxTokens = 2000,
            OutputConfig = new BetaOutputConfig { Effort = Effort.Low },
            Betas = ["server-side-fallback-2026-07-01"],
            Fallbacks = new Default(),
            Messages =
            [
                new BetaUserMessageParam
                {
                    Content = new List<BetaContentBlockParam>
                    {
                        new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = data, MediaType = MediaType.ImageJpeg } },
                        new BetaTextBlockParam { Text = Prompt },
                    },
                },
            ],
        }, ct);
        if (response.StopReason == "refusal") return [];
        var text = string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        return Parse(text, page.Width, page.Height);
    }

    /// <summary>Lit la réponse JSON (coordonnées 0-1000) et la convertit en cadres agrandis de 15 %.</summary>
    public static IReadOnlyList<Box> Parse(string answer, int width, int height)
    {
        var json = JsonArray().Match(answer);
        if (!json.Success) return [];
        var boxes = new List<Box>();
        try
        {
            using var doc = JsonDocument.Parse(json.Value);
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("box", out var b) || b.GetArrayLength() != 4) continue;
                var v = b.EnumerateArray().Select(e => e.GetDouble()).ToArray();
                double x0 = Math.Min(v[0], v[2]) * width / 1000, x1 = Math.Max(v[0], v[2]) * width / 1000;
                double y0 = Math.Min(v[1], v[3]) * height / 1000, y1 = Math.Max(v[1], v[3]) * height / 1000;
                var box = new Box((int)x0, (int)y0, (int)(x1 - x0), (int)(y1 - y0));
                boxes.Add(box.Inflate(Math.Max(8, box.Width * 15 / 200), Math.Max(8, box.Height * 15 / 200)).Clamp(width, height));
            }
        }
        catch (JsonException) { return []; }
        return boxes;
    }

    [GeneratedRegex(@"\[[\s\S]*\]")]
    private static partial Regex JsonArray();
}

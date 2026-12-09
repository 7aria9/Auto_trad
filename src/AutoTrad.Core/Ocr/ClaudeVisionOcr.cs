using Anthropic;
using Anthropic.Models.Beta.Messages;
using OpenCvSharp;

namespace AutoTrad.Core.Ocr;

/// <summary>
/// Lecture du texte par Claude (vision) : bien plus robuste que Tesseract sur les polices stylisées,
/// le texte sur fond dessiné ou les petites images. Une requête par bulle (en parallèle), donc payant.
/// </summary>
public sealed class ClaudeVisionOcr : IOcrEngine
{
    private const string Prompt =
        "This image is one speech bubble cropped from an English manhwa/webtoon page. " +
        "Transcribe the dialogue text exactly as written, joining the lines with spaces. " +
        "Ignore the bubble outline, the artwork and any watermark. " +
        "If there is no readable text, answer with nothing. Answer with the text only.";

    private readonly AnthropicClient _client;
    private readonly string _model;

    public ClaudeVisionOcr(string apiKey, string model = "claude-opus-5-5")
    {
        _client = new AnthropicClient { ApiKey = apiKey };
        _model = model;
    }

    public string Recognize(Mat bubbleCrop, Mat? textMask = null)
    {
        using var hidden = HideFarFromLetters(bubbleCrop, textMask);
        return RecognizeAsync(hidden ?? bubbleCrop).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Repeint en blanc ce qui est loin des lettres du masque (plus d'une hauteur et demie de lettre) : le texte
    /// d'une bulle voisine qui chevauche le rectangle n'est alors plus envoyé. Null si rien à cacher.
    /// </summary>
    public static Mat? HideFarFromLetters(Mat crop, Mat? textMask)
    {
        if (textMask is null || textMask.Size() != crop.Size() || Cv2.CountNonZero(textMask) < 20) return null;
        var letterHeight = Analysis.FreeText.LetterHeight(textMask, out _);
        if (letterHeight <= 0) return null;
        using var notLetters = new Mat();
        Cv2.BitwiseNot(textMask, notLetters);
        using var distance = new Mat();
        Cv2.DistanceTransform(notLetters, distance, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        using var far = distance.Threshold(letterHeight * 1.5, 255, ThresholdTypes.Binary);
        using var far8 = new Mat();
        far.ConvertTo(far8, MatType.CV_8UC1);
        if (Cv2.CountNonZero(far8) == 0) return null;
        var result = crop.Clone();
        result.SetTo(Scalar.All(255), far8);
        return result;
    }

    public async Task<string> RecognizeAsync(Mat bubbleCrop, CancellationToken ct = default)
    {
        // Agrandir les petites bulles : la lecture est plus fiable.
        using var image = bubbleCrop.Width < 400 ? bubbleCrop.Resize(new Size(), 2, 2, InterpolationFlags.Cubic) : bubbleCrop.Clone();
        var png = Convert.ToBase64String(image.ImEncode(".png"));

        var response = await _client.Beta.Messages.Create(new MessageCreateParams
        {
            Model = _model,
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
                        new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = png, MediaType = MediaType.ImagePng } },
                        new BetaTextBlockParam { Text = Prompt },
                    },
                },
            ],
        }, ct);

        if (response.StopReason == "refusal") return "";
        var text = string.Concat(response.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        return TextCleanup.Normalize(text);
    }
}

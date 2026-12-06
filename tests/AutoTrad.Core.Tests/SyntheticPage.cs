using OpenCvSharp;

namespace AutoTrad.Core.Tests;

/// <summary>Génère une fausse page de manhwa : fond dessiné + bulles blanches ovales avec du texte noir.</summary>
internal static class SyntheticPage
{
    public static readonly Rect Bubble1 = new(60, 80, 320, 160);
    public static readonly Rect Bubble2 = new(240, 420, 280, 140);

    public static Mat Create()
    {
        var img = new Mat(new Size(600, 700), MatType.CV_8UC3, new Scalar(90, 140, 190));
        // "Dessin" de fond : traits sombres pour piéger les détecteurs naïfs.
        for (var i = 0; i < 600; i += 37) img.Line(new Point(i, 0), new Point(600 - i, 700), new Scalar(30, 30, 30), 3);

        DrawBubble(img, Bubble1, "HEY! WHERE", "ARE YOU GOING?");
        DrawBubble(img, Bubble2, "I'M LEAVING.");
        return img;
    }

    private static void DrawBubble(Mat img, Rect r, params string[] lines)
    {
        var center = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
        var axes = new Size(r.Width / 2, r.Height / 2);
        img.Ellipse(center, axes, 0, 0, 360, Scalar.White, -1, LineTypes.AntiAlias);
        img.Ellipse(center, axes, 0, 0, 360, Scalar.Black, 3, LineTypes.AntiAlias);
        var y = center.Y - (lines.Length - 1) * 16;
        foreach (var line in lines)
        {
            var size = Cv2.GetTextSize(line, HersheyFonts.HersheyDuplex, 0.8, 2, out _);
            img.PutText(line, new Point(center.X - size.Width / 2, y + size.Height / 2), HersheyFonts.HersheyDuplex, 0.8, Scalar.Black, 2, LineTypes.AntiAlias);
            y += 32;
        }
    }
}

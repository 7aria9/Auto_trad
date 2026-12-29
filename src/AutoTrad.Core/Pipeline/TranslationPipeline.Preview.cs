using AutoTrad.Core.Analysis;
using AutoTrad.Core.Models;
using OpenCvSharp;
using SkiaSharp;

namespace AutoTrad.Core.Pipeline;

/// <summary>Image d'aperçu prête à afficher : pixels BGRA opaques, ligne après ligne.</summary>
public sealed class PreviewImage(int width, int height, int rowBytes, byte[] pixels, int redrawn, int total)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public int RowBytes { get; } = rowBytes;
    public byte[] Pixels { get; } = pixels;
    /// <summary>Bulles réellement refaites (effacement ou texte) par ce rendu.</summary>
    public int RedrawnBubbles { get; } = redrawn;
    public int TotalBubbles { get; } = total;
}

public sealed partial class TranslationPipeline
{
    private readonly object _previewLock = new();
    private readonly List<PreviewState> _previews = new(); // du plus ancien au plus récent

    /// <summary>Mémoire maximale (octets) des aperçus gardés ; la page en cours est toujours gardée.</summary>
    public long MaxPreviewBytes { get; set; } = 700L * 1024 * 1024;

    /// <summary>
    /// Aperçu de la page (toutes les bulles traduites, validées ou non). La page rendue reste en mémoire :
    /// au rendu suivant, seules les bulles modifiées (cadre, texte, style, contour…), ajoutées ou supprimées
    /// sont effacées et réécrites ; le reste de l'image est réutilisé tel quel.
    /// Une annulation laisse l'aperçu dans un état cohérent : le travail restant sera fait au rendu suivant.
    /// </summary>
    public PreviewImage RenderPreview(PageDocument page, IProgress<RenderProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        lock (_previewLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stamp = File.GetLastWriteTimeUtc(page.ImagePath).Ticks;
            var state = _previews.FirstOrDefault(s => s.ImagePath == page.ImagePath && s.Stamp == stamp);
            if (state is null)
            {
                foreach (var stale in _previews.Where(s => s.ImagePath == page.ImagePath).ToList())
                {
                    _previews.Remove(stale);
                    stale.Dispose();
                }
                state = new PreviewState(page.ImagePath, stamp, LoadImage(page.ImagePath));
            }
            else _previews.Remove(state);
            _previews.Add(state);
            while (_previews.Count > 1 && _previews.Sum(s => s.Bytes) > MaxPreviewBytes)
            {
                _previews[0].Dispose();
                _previews.RemoveAt(0);
            }
            try
            {
                return UpdatePreview(state, page, stamp, progress, cancellationToken);
            }
            catch (OperationCanceledException) { throw; } // état resté cohérent
            catch
            {
                _previews.Remove(state);
                state.Dispose();
                throw;
            }
        }
    }

    private PreviewImage UpdatePreview(PreviewState state, PageDocument page, long stamp,
        IProgress<RenderProgress>? progress, CancellationToken ct)
    {
        var bubbles = page.Bubbles.Where(b => !b.Skip && !string.IsNullOrWhiteSpace(b.TranslatedText)).ToList();

        // 1. Rapprocher les bulles actuelles de celles déjà rendues (même effacement = même clé).
        var pool = new Dictionary<string, Queue<PreviewItem>>();
        foreach (var item in state.Items)
        {
            if (!pool.TryGetValue(item.EraseKey, out var q)) pool[item.EraseKey] = q = new Queue<PreviewItem>();
            q.Enqueue(item);
        }
        var items = new List<PreviewItem>(bubbles.Count);
        foreach (var b in bubbles)
        {
            var eraseKey = EraseKey(page, stamp, b);
            var textKey = TextKey(b);
            if (pool.TryGetValue(eraseKey, out var q) && q.Count > 0)
            {
                var item = q.Dequeue();
                item.Bubble = b;
                if (item.TextKey != textKey)
                {
                    item.DropText(state);
                    item.TextKey = textKey;
                }
                items.Add(item);
            }
            else items.Add(new PreviewItem(eraseKey, textKey, b));
        }

        // 2. Bulles disparues ou dont le cadre a changé : on remet l'image d'origine à leur place,
        //    et on refait l'effacement des bulles qui touchent ces zones.
        var restore = new List<Rect>();
        foreach (var gone in pool.Values.SelectMany(q => q))
        {
            gone.DropText(state);
            if (gone.EraseArea is { } area) restore.Add(area);
        }
        foreach (var item in items)
            if (item.Erased && restore.Any(r => Intersects(r, item.EraseArea!.Value)))
                item.Erased = false; // avant de toucher à l'image : un arrêt en cours de route reste cohérent
        state.Items = items;
        foreach (var r in restore)
        {
            using (var src = new Mat(state.Original, r))
            using (var dst = new Mat(state.Erased, r))
                src.CopyTo(dst);
            state.Dirty.Add(r);
        }

        var shapes = new Dictionary<PreviewItem, (RotatedPatch? Patch, BubbleShape Shape)>();
        (RotatedPatch? Patch, BubbleShape Shape) ShapeOf(PreviewItem item)
        {
            if (shapes.TryGetValue(item, out var s)) return s;
            var b = item.Bubble;
            var patch = RotatedPatch.IsRotated(b.Angle) ? RotatedPatch.Extract(state.Original, b.Bounds, b.Angle) : null;
            s = (patch, RenderShape(page, b, patch, state.Original));
            shapes[item] = s;
            return s;
        }

        var toErase = items.Where(i => !i.Erased).ToList();
        var toWrite = items.Where(i => i.Picture is null).ToList();
        var work = toErase.Count + toWrite.Count;
        var redrawn = toErase.Concat(toWrite).Distinct().Count();
        var done = 0;
        try
        {
            // 3. Effacement des bulles concernées seulement (mémoire d'effacement d'abord, LaMa sinon).
            foreach (var item in toErase)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new RenderProgress($"Effacement bulle {item.Bubble.Index}", done++, work));
                if (item.EraseArea is null)
                {
                    var (patch, shape) = ShapeOf(item);
                    item.EraseArea = EraseArea(patch, shape, state.Original);
                }
                var area = item.EraseArea.Value;
                if (area.Width > 0 && area.Height > 0 && !_eraseCache.TryApply(item.EraseKey, state.Erased))
                {
                    var (patch, shape) = ShapeOf(item);
                    using var before = new Mat(state.Erased, area).Clone();
                    Erase(state.Erased, patch, shape, item.Bubble.Eraser);
                    _eraseCache.Store(item.EraseKey, state.Erased, area, before);
                }
                item.Erased = true;
                if (area.Width > 0 && area.Height > 0) state.Dirty.Add(area);
            }

            // 4. Mise en page du texte des bulles concernées seulement.
            foreach (var item in toWrite)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new RenderProgress($"Écriture bulle {item.Bubble.Index}", done++, work));
                var (patch, shape) = ShapeOf(item);
                RecordText(state, item, patch, shape);
            }
        }
        finally
        {
            foreach (var (patch, shape) in shapes.Values)
            {
                shape.Dispose();
                patch?.Dispose();
            }
        }

        // 5. Recomposition des zones modifiées : image effacée, puis le texte de toutes les bulles qui les touchent.
        Compose(state);
        progress?.Report(new RenderProgress("Aperçu prêt", work, work));
        var bitmap = state.Composed;
        return new PreviewImage(bitmap.Width, bitmap.Height, bitmap.RowBytes, bitmap.GetPixelSpan().ToArray(), redrawn, items.Count);
    }

    /// <summary>Ce qui change l'écriture d'une bulle (en plus de son cadre).</summary>
    private static string TextKey(Bubble b) =>
        FormattableString.Invariant($"{b.EffectiveStyle}|{b.Outline}|{b.Font}|{b.FontFamily}|{b.FontSize}|{b.Vertical}|{b.Horizontal}|{b.SourceText}|{b.TranslatedText}");

    /// <summary>Enregistre l'écriture de la traduction (rejouée ensuite telle quelle) et mesure la zone qu'elle couvre.</summary>
    private void RecordText(PreviewState state, PreviewItem item, RotatedPatch? patch, BubbleShape shape)
    {
        int w = state.Original.Width, h = state.Original.Height;
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, w, h));
        DrawTranslation(canvas, item.Bubble, patch, shape);
        item.Picture = recorder.EndRecording();

        // Zone réellement couverte : le texte est rejoué sur un calque transparent autour du cadre
        // (large marge pour les contours, halos et ombres), puis on garde les pixels non transparents.
        var frame = Box.Union(RotatedPatch.BoundingBox(item.Bubble.Bounds, item.Bubble.Angle), shape.Bounds);
        var margin = Math.Max(frame.Width, frame.Height) / 2 + 64;
        var window = new Box(frame.X - margin, frame.Y - margin, frame.Width + 2 * margin, frame.Height + 2 * margin).Clamp(w, h);
        if (window.Width <= 0 || window.Height <= 0) { item.TextArea = null; return; }
        using var layer = new SKBitmap(new SKImageInfo(window.Width, window.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        layer.Erase(SKColors.Transparent);
        using (var c = new SKCanvas(layer))
        {
            c.Translate(-window.X, -window.Y);
            c.DrawPicture(item.Picture);
        }
        using var pixels = Mat.FromPixelData(window.Height, window.Width, MatType.CV_8UC4, layer.GetPixels(), layer.RowBytes);
        using var alpha = pixels.ExtractChannel(3);
        var box = Cv2.BoundingRect(alpha);
        if (box.Width == 0 || box.Height == 0) { item.TextArea = null; return; }
        var touchesEdge = box.X == 0 || box.Y == 0 || box.Right >= window.Width || box.Bottom >= window.Height;
        // Texte qui déborde du calque (rare) : toute la largeur de la page sur la hauteur du calque.
        item.TextArea = touchesEdge
            ? new Rect(0, window.Y, w, window.Height)
            : new Rect(window.X + box.X - 2, window.Y + box.Y - 2, box.Width + 4, box.Height + 4).Intersect(new Rect(0, 0, w, h));
        state.Dirty.Add(item.TextArea.Value);
    }

    private static void Compose(PreviewState state)
    {
        if (state.Dirty.Count == 0) return;
        var bounds = new Rect(0, 0, state.Original.Width, state.Original.Height);
        using var composed = Mat.FromPixelData(state.Composed.Height, state.Composed.Width, MatType.CV_8UC4,
            state.Composed.GetPixels(), state.Composed.RowBytes);
        using var canvas = new SKCanvas(state.Composed);
        foreach (var rect in Merge(state.Dirty.Select(r => r.Intersect(bounds)).Where(r => r.Width > 0 && r.Height > 0)))
        {
            using (var src = new Mat(state.Erased, rect))
            using (var dst = new Mat(composed, rect))
                Cv2.CvtColor(src, dst, ColorConversionCodes.BGR2BGRA);
            canvas.Save();
            canvas.ClipRect(new SKRect(rect.X, rect.Y, rect.Right, rect.Bottom));
            foreach (var item in state.Items)
                if (item.Picture is not null && item.TextArea is { } area && Intersects(area, rect))
                    canvas.DrawPicture(item.Picture);
            canvas.Restore();
        }
        canvas.Flush();
        state.Dirty.Clear();
    }

    /// <summary>Regroupe les rectangles qui se touchent, pour ne recomposer chaque zone qu'une fois.</summary>
    private static List<Rect> Merge(IEnumerable<Rect> rects)
    {
        var result = rects.ToList();
        for (var merged = true; merged;)
        {
            merged = false;
            for (var i = 0; i < result.Count && !merged; i++)
                for (var j = i + 1; j < result.Count; j++)
                {
                    if (!Intersects(result[i], result[j])) continue;
                    result[i] = result[i].Union(result[j]);
                    result.RemoveAt(j);
                    merged = true;
                    break;
                }
        }
        return result;
    }

    private static bool Intersects(Rect a, Rect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    private void DisposePreviews()
    {
        lock (_previewLock)
        {
            foreach (var s in _previews) s.Dispose();
            _previews.Clear();
        }
    }

    /// <summary>Une bulle telle qu'elle figure dans l'aperçu gardé en mémoire.</summary>
    private sealed class PreviewItem(string eraseKey, string textKey, Bubble bubble)
    {
        public string EraseKey { get; } = eraseKey;
        public string TextKey { get; set; } = textKey;
        public Bubble Bubble { get; set; } = bubble;
        /// <summary>Son effacement est présent dans l'image effacée.</summary>
        public bool Erased { get; set; }
        public Rect? EraseArea { get; set; }
        /// <summary>Écriture de la traduction, rejouée à chaque recomposition de sa zone.</summary>
        public SKPicture? Picture { get; set; }
        public Rect? TextArea { get; set; }

        /// <summary>Oublie l'écriture actuelle ; sa zone sera recomposée.</summary>
        public void DropText(PreviewState state)
        {
            if (TextArea is { } area) state.Dirty.Add(area);
            Picture?.Dispose();
            Picture = null;
            TextArea = null;
        }
    }

    /// <summary>Aperçu d'une page gardé en mémoire : image d'origine, image effacée, image finale et bulles rendues.</summary>
    private sealed class PreviewState : IDisposable
    {
        public PreviewState(string imagePath, long stamp, Mat original)
        {
            ImagePath = imagePath;
            Stamp = stamp;
            Original = original;
            Erased = original.Clone();
            Composed = new SKBitmap(new SKImageInfo(original.Width, original.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using var composed = Mat.FromPixelData(original.Height, original.Width, MatType.CV_8UC4, Composed.GetPixels(), Composed.RowBytes);
            Cv2.CvtColor(original, composed, ColorConversionCodes.BGR2BGRA);
        }

        public string ImagePath { get; }
        public long Stamp { get; }
        public Mat Original { get; }
        /// <summary>Image d'origine dont le texte des bulles de <see cref="Items"/> marquées effacées est effacé.</summary>
        public Mat Erased { get; }
        /// <summary>Image affichée : <see cref="Erased"/> + traductions, sauf dans les zones <see cref="Dirty"/>.</summary>
        public SKBitmap Composed { get; }
        public List<PreviewItem> Items { get; set; } = new();
        /// <summary>Zones de <see cref="Composed"/> à recomposer.</summary>
        public List<Rect> Dirty { get; } = new();
        public long Bytes => (long)Original.Width * Original.Height * 10;

        public void Dispose()
        {
            foreach (var item in Items) item.Picture?.Dispose();
            Items.Clear();
            Original.Dispose();
            Erased.Dispose();
            Composed.Dispose();
        }
    }
}

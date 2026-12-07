using OpenCvSharp;

namespace AutoTrad.Core.Pipeline;

/// <summary>Où en est le rendu d'une page : étape, bulles traitées, total.</summary>
public sealed record RenderProgress(string Step, int Done, int Total)
{
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);
}

/// <summary>
/// Pixels effacés de chaque bulle, gardés en mémoire : l'aperçu est recalculé à chaque validation ou retouche
/// du texte, et l'effacement (LaMa surtout) ne dépend que de l'image et du cadre, pas de la traduction.
/// On ne garde que les pixels qui ont changé (les lettres), dans leur rectangle englobant.
/// </summary>
internal sealed class EraseCache : IDisposable
{
    private sealed record Entry(Rect Area, Mat Pixels, Mat Mask, long Bytes);

    private readonly Dictionary<string, Entry> _entries = new();
    private readonly LinkedList<string> _order = new(); // du plus ancien au plus récent
    private readonly object _lock = new();
    private long _bytes;

    /// <summary>Taille maximale (octets) ; au-delà, les entrées les plus anciennes sont oubliées.</summary>
    public long MaxBytes { get; init; } = 400L * 1024 * 1024;

    /// <summary>Recopie dans <paramref name="image"/> l'effacement mémorisé ; false s'il n'y en a pas.</summary>
    public bool TryApply(string key, Mat image)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var e)) return false;
            if (e.Area.Right > image.Width || e.Area.Bottom > image.Height) return false;
            if (e.Pixels.Width > 0)
                using (var dst = new Mat(image, e.Area)) e.Pixels.CopyTo(dst, e.Mask);
            _order.Remove(key);
            _order.AddLast(key);
            return true;
        }
    }

    /// <summary>Mémorise ce qui a changé dans <paramref name="area"/> entre <paramref name="before"/> et l'image.</summary>
    public void Store(string key, Mat image, Rect area, Mat before)
    {
        using var after = new Mat(image, area);
        using var diff = new Mat();
        Cv2.Absdiff(after, before, diff);
        using var gray = diff.Channels() == 1 ? diff.Clone() : diff.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var changed = gray.Threshold(0, 255, ThresholdTypes.Binary);
        var box = Cv2.BoundingRect(changed);
        Entry entry;
        if (box.Width == 0 || box.Height == 0)
            entry = new Entry(area, new Mat(), new Mat(), 0);
        else
        {
            var pixels = new Mat(after, box).Clone();
            var mask = new Mat(changed, box).Clone();
            entry = new Entry(new Rect(area.X + box.X, area.Y + box.Y, box.Width, box.Height), pixels, mask,
                (long)box.Width * box.Height * 4);
        }
        lock (_lock)
        {
            if (_entries.Remove(key, out var old)) { _order.Remove(key); Release(old); }
            _entries[key] = entry;
            _order.AddLast(key);
            _bytes += entry.Bytes;
            while (_bytes > MaxBytes && _order.First is { } first && first.Value != key)
            {
                _order.RemoveFirst();
                if (_entries.Remove(first.Value, out var e)) Release(e);
            }
        }
    }

    private void Release(Entry e)
    {
        _bytes -= e.Bytes;
        e.Pixels.Dispose();
        e.Mask.Dispose();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var e in _entries.Values) Release(e);
            _entries.Clear();
            _order.Clear();
        }
    }
}

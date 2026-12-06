using AutoTrad.Core.Models;

namespace AutoTrad.Core.Detection;

internal static class Nms
{
    /// <summary>Suppression des non-maxima, puis tri dans l'ordre de lecture (haut en bas, gauche à droite).</summary>
    public static List<(Box Box, float Confidence)> Apply(List<(Box Box, float Confidence)> items, double iouThreshold)
    {
        var kept = new List<(Box Box, float Confidence)>();
        foreach (var item in items.OrderByDescending(i => i.Confidence).ThenByDescending(i => i.Box.Area))
        {
            if (kept.Any(k => k.Box.IoU(item.Box) > iouThreshold || Contains(k.Box, item.Box))) continue;
            kept.Add(item);
        }
        return kept.OrderBy(k => k.Box.Y).ThenBy(k => k.Box.X).ToList();
    }

    private static bool Contains(Box outer, Box inner) =>
        inner.X >= outer.X && inner.Y >= outer.Y && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;
}

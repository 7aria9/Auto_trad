using AutoTrad.Core.Models;
using OpenCvSharp;

namespace AutoTrad.Core.Detection;

/// <summary>Trouve les textes hors bulles (titres, narration, noms de techniques) sur une page.</summary>
public interface IFreeTextFinder
{
    IReadOnlyList<Box> Find(Mat page);
}

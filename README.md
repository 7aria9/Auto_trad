# AutoTrad — traduction automatique de manhwa

Programme C# (.NET 8) qui charge une image ou un chapitre entier, détecte les bulles de dialogue,
lit le texte anglais (OCR), le traduit automatiquement, vous laisse relire et valider, puis efface
le texte d'origine et écrit la traduction à sa place.

![Avant / après](docs/avant-apres.png)

## Ce qui tourne en local, ce qui passe par une API

| Étape | Outil | Local ? |
|---|---|---|
| Détection des bulles | Modèle YOLO ONNX (optionnel) via ONNX Runtime, sinon détection par contours OpenCV | Oui |
| OCR (anglais) | Tesseract 5 | Oui |
| Traduction | **Claude** (par défaut), **DeepL**, ou **Ollama** | Claude/DeepL : API. Ollama : 100 % local |
| Effacement du texte | OpenCV (repeint du fond uni, sinon inpainting) | Oui |
| Écriture de la traduction | SkiaSharp, taille de police ajustée à la bulle | Oui |

## Structure

```
src/AutoTrad.Core    Bibliothèque : tout le pipeline (réutilisable)
  Detection/         ContourBubbleDetector, YoloBubbleDetector (ONNX, découpe des longues bandes)
  Ocr/               TesseractOcrEngine + nettoyage du texte
  Translation/       ClaudeTranslator, DeepLTranslator, OllamaTranslator, ManualTranslator
  Inpainting/        OpenCvTextEraser (efface sans toucher au contour de la bulle)
  Rendering/         TextRenderer (retour à la ligne, taille auto, typographie française)
  Pipeline/          TranslationPipeline, AppSettings, PipelineFactory
src/AutoTrad.App     Appli de bureau Avalonia (Windows / macOS / Linux) : relecture et validation
src/AutoTrad.Cli     Ligne de commande pour le traitement par lot
tests/               Tests xUnit sur des pages synthétiques
```

## Installation

1. Installer le [SDK .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Télécharger les données d'OCR anglais : `./tools/telecharger-modeles.ps1`
   (ou placer `eng.traineddata` dans `models/tessdata/`).
3. *(Optionnel)* Placer un modèle YOLO de détection de bulles exporté en ONNX dans `models/bubbles.onnx`
   (`yolo export model=bulles.pt format=onnx`). Sans modèle, la détection par contours est utilisée :
   elle marche bien sur les bulles blanches, moins sur les bulles colorées ou les textes hors bulle.
4. Choisir le moteur de traduction et fournir sa clé **dans une variable d'environnement**
   (jamais dans un fichier du dépôt) :
   - Claude : `ANTHROPIC_API_KEY` (clé sur https://console.anthropic.com).
   - DeepL : `DEEPL_API_KEY` (offre gratuite : 500 000 caractères/mois).
   - Ollama : installer https://ollama.com puis `ollama pull qwen2.5:14b`. Aucune clé.

Sous Windows, Tesseract a besoin du [redistribuable Visual C++](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist).

## Utilisation

### Appli de bureau

```
dotnet run --project src/AutoTrad.App
```

1. **Ouvrir des images** ou **Ouvrir un dossier** (les pages sont triées dans l'ordre : 1, 2, …, 10).
2. **Analyser et traduire** : bulles détectées, texte lu puis traduit page par page (le moteur voit
   toute la page pour garder le contexte du dialogue).
3. Relire à droite : corriger l'OCR ou la traduction, cocher **Validée** (ou **Ignorer** pour un faux positif).
   Cliquer sur un cadre dans l'image sélectionne la bulle. Cadre rouge = à valider, vert = validée.
4. **Aperçu** pour voir le rendu final, **Enregistrer le projet** pour reprendre plus tard.
5. **Exporter** : seules les bulles validées sont remplacées.

![Appli](docs/appli.png)

### Ligne de commande

```
autotrad analyze chapitre12/ -p ch12.json     # détecte, lit, traduit, enregistre le projet
# relire ch12.json (champ "Validated": true), ou l'ouvrir dans l'appli
autotrad render -p ch12.json -o ch12-fr/       # réinsère les traductions validées
autotrad run chapitre12/ -o ch12-fr/           # tout d'un coup, sans relecture
```

Options : `--translator claude|deepl|ollama|manual`, `--target FR`, `--settings autre.json`.

## Réglages (`autotrad.settings.json`)

- `Translator`, `ClaudeModel` (défaut `claude-opus-5-5`), `ClaudeEffort`, `OllamaModel`…
- `Translation.Glossary` : noms de personnages, techniques, guildes… toujours traduits pareil.
  Exemple : `{ "Hunter": "Chasseur", "Gate": "Portail" }`.
- `Translation.Context` : contexte de la série (ton, tutoiement…), transmis à Claude/Ollama.
- `TextStyle` : police (`FontPath` vers un .ttf de BD conseillé), majuscules, tailles min/max, contour blanc.

## Développement

```
dotnet build
dotnet test
```

Sous Linux, Tesseract cherche `x64/libtesseract50.so`, `x64/libleptonica-1.82.0.so` et `libdl.so`
à côté de l'exécutable : installer `libtesseract-dev` puis créer ces liens symboliques vers les
bibliothèques système.

## Pistes suivantes

- Inpainting LaMa (ONNX) pour les bulles sur fond dessiné.
- PaddleOCR en option pour les polices difficiles.
- Détection du texte hors bulle (narrations, onomatopées) avec un modèle YOLO à plusieurs classes.

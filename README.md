# AutoTrad — traduction automatique de manhwa

Programme C# (.NET 8) qui charge une image ou un chapitre entier, détecte les bulles de dialogue,
lit le texte anglais (OCR), le traduit automatiquement, vous laisse relire et valider, puis efface
le texte d'origine et écrit la traduction à sa place.

![Avant / après](docs/avant-apres-webtoon.png)

## Ce qui tourne en local, ce qui passe par une API

| Étape | Outil | Local ? |
|---|---|---|
| Détection des bulles | Modèle YOLO ONNX (optionnel) via ONNX Runtime, sinon détection par contours OpenCV | Oui |
| OCR (anglais) | **PaddleOCR** (PP-OCRv6, via ONNX Runtime) par défaut, Tesseract 5 en secours, ou **Claude (vision)** en option | PaddleOCR et Tesseract : oui. Claude : API |
| Traduction | **Claude** (par défaut), **DeepL**, ou **Ollama** | Claude/DeepL : API. Ollama : 100 % local |
| Effacement du texte | Fond uni : repeint à la couleur du fond. Sinon **LaMa** (IA, par défaut) ou inpainting OpenCV | Oui |
| Écriture de la traduction | SkiaSharp, taille de police ajustée à la bulle | Oui |

## Structure

```
src/AutoTrad.Core    Bibliothèque : tout le pipeline (réutilisable)
  Detection/         ContourBubbleDetector, YoloBubbleDetector (ONNX, découpe des longues bandes)
  Ocr/               PaddleOcrEngine, TesseractOcrEngine (+ OutlinedText), ClaudeVisionOcr, nettoyage du texte
  Translation/       ClaudeTranslator, DeepLTranslator, OllamaTranslator, ManualTranslator
  Inpainting/        LamaTextEraser (IA LaMa, fonds dessinés), OpenCvTextEraser (efface sans toucher au contour de la bulle)
  Rendering/         TextRenderer (retour à la ligne, taille auto, typographie française)
  Pipeline/          TranslationPipeline, AppSettings, PipelineFactory
src/AutoTrad.App     Appli de bureau Avalonia (Windows / macOS / Linux) : relecture et validation
src/AutoTrad.Cli     Ligne de commande pour le traitement par lot
tests/               Tests xUnit sur des pages synthétiques
```

## Télécharger l'exe (Windows)

À chaque merge sur `main`, GitHub compile automatiquement l'appli : ouvrez la page
**Releases** du dépôt, téléchargez `AutoTrad-win-x64.zip`, décompressez-le et lancez `AutoTrad.exe`.
Rien d'autre à installer (.NET, OCR anglais et bibliothèques Visual C++ sont inclus).

Au premier lancement, ouvrez **Options › Paramètres et clés d'API** pour saisir votre clé Claude
(ou DeepL). Les réglages sont enregistrés dans `%APPDATA%\AutoTrad` et conservés d'une version à
l'autre ; les clés y sont chiffrées pour votre compte Windows (DPAPI).

### Polices Komika

Les traductions sont écrites avec la famille **Komika** (« Komika Text » par défaut). Elle n'est pas
livrée dans le zip : elle est gratuite, mais ses conditions ne disent pas clairement qu'on peut la
redistribuer dans un logiciel. Téléchargez-la (1001fonts.com, fontsquirrel.com…), puis déposez les
`.ttf` dans **Options › Texte › Dossier des polices** (`%APPDATA%\AutoTrad\fonts`), dans le dossier
`fonts` à côté de l'exe, ou installez-les dans Windows. En attendant, Comic Neue (licence libre OFL,
livrée) est utilisée.

## Installation depuis les sources

1. Installer le [SDK .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Télécharger les modèles d'OCR (PaddleOCR et Tesseract anglais) : `./tools/telecharger-modeles.ps1`
   (voir `models/README.md`).
3. *(Optionnel)* Placer un modèle YOLO de détection de bulles exporté en ONNX dans `models/bubbles.onnx`
   (`yolo export model=bulles.pt format=onnx`). Sans modèle, la détection par contours est utilisée :
   elle marche bien sur les bulles blanches, moins sur les bulles colorées ou les textes hors bulle.
4. Choisir le moteur de traduction et saisir sa clé dans **Options** (ou, à défaut, dans une
   variable d'environnement — jamais dans un fichier du dépôt) :
   - Claude : `ANTHROPIC_API_KEY` (clé sur https://console.anthropic.com).
   - DeepL : `DEEPL_API_KEY` (offre gratuite : 500 000 caractères/mois).
   - Ollama : installer https://ollama.com puis `ollama pull qwen2.5:14b`. Aucune clé.

Sous Windows, Tesseract a besoin du [redistribuable Visual C++](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist).

## Utilisation

### Appli de bureau

```
dotnet run --project src/AutoTrad.App
```

1. **Ouvrir un dossier** (ou des images) : les pages sont triées dans l'ordre (1, 2, …, 10).
   Avec plusieurs images, l'appli demande s'il faut les traiter **comme une seule image** : elles sont
   alors mises bout à bout (l'une sous l'autre) et la détection se fait sur l'ensemble, pour les bulles
   coupées entre deux images. À l'export, l'image traduite est recoupée aux mêmes endroits, avec les
   noms et tailles d'origine. En ligne de commande : option `--fusion`.
   Un chapitre **.cbz** (zip d'images) s'ouvre directement : toutes ses images sont mises bout à bout
   sans poser la question, et l'export crée un `.cbz` traduit (`nom_FR.cbz`, mêmes noms et ordre d'images).
2. **① Analyser** (F5) : détection des bulles et lecture du texte. Gratuit avec l'OCR local (PaddleOCR ou Tesseract) :
   rien n'est envoyé à un service payant à cette étape.
3. **Corriger les cadres** si la détection s'est trompée :
   - clic sur un cadre pour le sélectionner, glisser pour le déplacer, poignées d'angle pour l'agrandir ou le réduire ;
   - **texte penché** : poignée ronde au-dessus du cadre sélectionné pour le faire pivoter (Maj : par pas de 15°),
     ou champ **Angle** dans la fiche de la bulle. La relecture redresse le texte avant de le lire, et la traduction
     est effacée puis écrite avec le même angle ;
   - **Supprimer** (Suppr) une fausse détection ;
   - **✎ Dessiner** un cadre autour d'une bulle oubliée ;
   - **Fusionner** (Ctrl+M) deux cadres sélectionnés avec Ctrl+clic, par exemple une bulle coupée en deux ;
   - **↻ Relire le texte** (Ctrl+R) pour relire les cadres modifiés (en orange).
4. **② Traduire** (F7) : seules les bulles sans traduction sont envoyées, vos corrections sont gardées.
5. Relire à droite : corriger la traduction, cocher **Validée** (ou **Ignorer**). La liste **Police**
   de chaque bulle montre le style détecté (normal, gras, italique, gras italique) et permet de le changer.
   Cadre rouge = à valider, vert = validée, orange = texte à relire.
6. **Aperçu** (F6) pour voir le rendu final, **Enregistrer le projet** (Ctrl+S) pour reprendre plus tard.
7. **Exporter** (Ctrl+E) : seules les bulles validées sont remplacées.

Raccourcis : Ctrl+O images, Ctrl+Maj+O dossier, F5 analyser, F7 traduire, Ctrl+Entrée tout valider,
Ctrl+plus / Ctrl+moins zoom, Ctrl+virgule Options.
Thème sombre par défaut ; bouton soleil/lune en haut à droite (ou Affichage › Thème sombre) pour passer en clair.

![Appli](docs/appli.png)

### Ligne de commande

```
autotrad analyze chapitre12/ -p ch12.json     # détecte et lit le texte (gratuit), enregistre le projet
# vérifier / corriger ch12.json, ou l'ouvrir dans l'appli
autotrad translate -p ch12.json                # traduit les bulles sans traduction (--force : toutes)
# valider (champ "Validated": true) dans le fichier ou dans l'appli
autotrad render -p ch12.json -o ch12-fr/       # réinsère les traductions validées
autotrad run chapitre12/ -o ch12-fr/           # tout d'un coup, sans relecture
```

Options : `--translator claude|deepl|ollama|manual`, `--target FR`, `--settings autre.json`.

## Réglages

Tout se règle dans **Options** de l'appli. Ils sont enregistrés dans
`%APPDATA%\AutoTrad\autotrad.settings.json` (les clés à part, chiffrées, dans `secrets.dat`).
Le fichier `autotrad.settings.json` livré à côté de l'exe ne sert que de valeurs par défaut.
La ligne de commande lit les mêmes réglages.

- `Eraser` : `lama` (défaut, redessine le fond sous les lettres) ou `opencv` (instantané, flou sur les fonds non unis).
- `Translator`, `ClaudeModel` (défaut `claude-opus-5-5`), `ClaudeEffort`, `OllamaModel`…
- `Translation.Glossary` : noms de personnages, techniques, guildes… toujours traduits pareil.
  Exemple : `{ "Hunter": "Chasseur", "Gate": "Portail" }`.
- `Translation.Context` : contexte de la série (ton, tutoiement…), transmis à Claude/Ollama.
- `TextStyle` : famille de police (`FontFamily`, « Komika Text » par défaut, puis `FallbackFamilies`),
  fichier précis (`FontPath`, optionnel), majuscules, tailles min/max, contour blanc.

## Développement

```
dotnet build
dotnet test
```

Sous Linux, Tesseract cherche `x64/libtesseract50.so`, `x64/libleptonica-1.82.0.so` et `libdl.so`
à côté de l'exécutable : installer `libtesseract-dev` puis créer ces liens symboliques vers les
bibliothèques système.

## Comment le texte est remplacé

Pour chaque bulle, `BubbleShape` analyse l'image d'origine : l'intérieur clair de la bulle (sans le
contour ni le dessin autour), les lettres seules (les morceaux de contour sont écartés) et la largeur
disponible ligne par ligne. Ensuite :

- lecture locale par **PaddleOCR** (choix par défaut) : un modèle trouve les lignes de texte dans la
  bulle, un second les lit, directement sur l'image en couleur. Il lit aussi les lettres blanches
  cernées de noir et les bulles entourées de traits (« THE CALL OF THE MYRIAD SWORDS...... », là où
  Tesseract lisait « THE CR THE SNAPS ») ;
- avec **Tesseract**, l'OCR ne voit que les lettres (plus de « / », « \ » ou « ~ » venant du contour), et
  les mots peu fiables sont écartés. Pour les lettres contourées, les lettres pleines sont reconstruites
  à partir de leur contour (`OutlinedText`) et la lecture la plus sûre est gardée ;
- l'effacement ne touche que les lettres ;
- la traduction est écrite en suivant la forme de la bulle (lignes plus courtes en haut et en bas d'un
  ovale), avec des lignes équilibrées et une taille plafonnée par celle du texte d'origine ;
- le style du texte d'origine est mesuré (`TextStyleDetector`) : épaisseur du trait par rapport à la
  hauteur des lettres pour le gras (comparée au texte courant de la page), inclinaison des traits
  verticaux pour l'italique. La variante correspondante de la famille Komika est utilisée ; si elle
  manque, le gras ou l'italique est simulé.

![Styles détectés : en haut le texte d'origine, en bas la traduction](docs/styles-polices.png)

### Textes hors bulles (titres, noms de techniques)

Tracez un cadre avec **✎ Dessiner** autour du texte, puis **↻ Relire le texte** : si le cadre n'est pas
une bulle blanche, il devient un **texte libre** (cadre violet ; modifiable dans la liste à côté de
« Police »). Pour ces textes :

- les lettres sont isolées en essayant plusieurs couches de couleur (Lab, HSV), avec un seuil global ou
  local, et Tesseract garde celle qui se lit le mieux ;
- l'effet est mesuré : dégradé vertical du remplissage, couleur et épaisseur du contour, halo ;
- l'original (lettres, contour, halo) est effacé, le fond est reconstruit, puis la traduction est écrite
  dans la police des titres (`TitleFontFamily`, « Komika Title » par défaut) avec le même effet, à la
  taille d'origine et dans la même casse.

Option : **Options › OCR et détection › Textes hors bulles** demande à Claude de repérer ces textes
pendant l'analyse (une requête payante par page).

La page de test `tests/AutoTrad.Core.Tests/Fixtures/webtoon-page.png` (générée par le script à côté)
reproduit les cas difficiles : bulles qui se chevauchent, marge blanche entre deux cases, nuages blancs.

## Pistes suivantes

- Détection locale (sans Claude) du texte hors bulle avec un modèle de détection de texte.

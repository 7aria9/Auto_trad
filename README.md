<p align="center"><img src="docs/icone.png" alt="AutoTrad" width="128"></p>

# AutoTrad — traduction automatique de manhwa

Programme Windows (C#, .NET 8) qui ouvre un chapitre de manhwa ou de webtoon en anglais, détecte les
bulles et les titres, lit le texte, le traduit en français, vous laisse relire et valider chaque bulle,
puis efface le texte d'origine et écrit la traduction à sa place.

![Avant / après](docs/avant-apres-webtoon.png)

## Points forts

- **Ouvre tout un chapitre** : dossier d'images, plusieurs images, ou archive **.cbz**. Les images d'un
  webtoon peuvent être mises bout à bout pour traiter une seule longue page, puis recoupées à l'export.
  Un `.cbz` ressort en `.cbz` traduit.
- **Analyse gratuite et locale** : détection des bulles et lecture du texte par **PaddleOCR** (IA locale),
  sans rien envoyer à un service payant. La traduction est une étape séparée, lancée seulement quand
  l'analyse vous convient.
- **Quatre moteurs de traduction** : **Claude** (meilleure qualité, par défaut), **DeepL**, **Ollama**
  (100 % local) ou **manuel**. Glossaire et contexte de la série pour garder les mêmes noms d'un chapitre à l'autre.
- **Effacement propre** : bulles unies repeintes directement, fonds dessinés et titres redessinés par
  **LaMa** (IA locale).
- **Titres et textes sur le dessin** traduits avec leur effet : couleur, dégradé, contour et halo.
- **Correction à la main** : déplacer, agrandir, **faire pivoter**, dessiner, fusionner ou supprimer les cadres.
- **Relecture confortable** : l'image et la liste des bulles défilent ensemble, bouton **Traduire** sur chaque
  bulle pour la retraduire seule, aperçu du résultat avant l'export.
- **Rien n'est remplacé sans votre accord** : seules les bulles **validées** sont écrites à l'export.
- Écriture dans la famille de polices **Komika**, avec gras et italique repris de l'original ; police et taille
  réglables bulle par bulle.
- Interface moderne en **thème sombre ou clair**.

| Thème sombre (par défaut) | Thème clair |
|---|---|
| ![Appli, thème sombre](docs/appli.png) | ![Appli, thème clair](docs/appli-clair.png) |

## Télécharger l'exe (Windows)

À chaque merge sur `main`, GitHub compile automatiquement l'appli et publie une nouvelle version dans les
[**Releases**](https://github.com/7aria9/Auto_trad/releases) du dépôt. Téléchargez `AutoTrad-win-x64.zip`,
décompressez-le et lancez `AutoTrad.exe`. Rien d'autre à installer : .NET, les modèles d'IA locaux
(PaddleOCR, LaMa), l'OCR Tesseract et les bibliothèques Visual C++ sont inclus.

### Premier lancement : Options et clés d'API

Ouvrez **Options › Paramètres et clés d'API** (Ctrl+virgule) :

- **Traduction** : moteur (claude, deepl, ollama, manual), langues source → cible, modèle Claude et niveau
  de réflexion, adresse et modèle Ollama, **glossaire** (une ligne par terme : `Hunter = Chasseur`) et
  **contexte** de la série (ton, tutoiement…).
- **Clés d'API** : clé Claude (Anthropic, https://console.anthropic.com) ou clé DeepL (offre gratuite :
  500 000 caractères par mois). Elles sont chiffrées pour votre compte Windows et ne quittent votre PC que
  pour appeler le service choisi. Ollama n'a pas besoin de clé.
- **OCR et effacement** : lecture du texte (paddleocr, tesseract ou claude), effacement (lama ou opencv),
  modèle de bulles optionnel, recherche des titres par Claude.
- **Texte** : famille de police, dossier des polices, majuscules, tailles minimale et maximale, contour blanc.

![Options](docs/options.png)

Les réglages sont enregistrés dans `%APPDATA%\AutoTrad\autotrad.settings.json` (les clés à part, chiffrées,
dans `secrets.dat`) et sont conservés d'une version à l'autre.

### Polices Komika

Les traductions sont écrites avec la famille **Komika** (« Komika Text » pour les bulles, « Komika Title »
pour les titres). Elle n'est pas livrée dans le zip : elle est gratuite, mais ses conditions ne disent pas
clairement qu'on peut la redistribuer dans un logiciel. Téléchargez-la (1001fonts.com, fontsquirrel.com…),
puis déposez les fichiers `.ttf` dans **`%APPDATA%\AutoTrad\fonts`** (bouton **Options › Texte › Dossier des
polices**) et rouvrez Options. Le dossier `fonts` à côté de l'exe et les polices installées dans Windows
marchent aussi. En attendant, Comic Neue (licence libre OFL, livrée) est utilisée.

## Utilisation

![Écran d'accueil](docs/accueil.png)

1. **Ouvrir** un dossier (Ctrl+Maj+O), des images ou un `.cbz` (Ctrl+O). Les pages sont triées dans l'ordre
   (1, 2, …, 10). Avec plusieurs images, l'appli propose de les traiter **comme une seule image** (mises
   l'une sous l'autre) : utile pour les bulles coupées entre deux images. À l'export, l'image traduite est
   recoupée aux mêmes endroits, avec les noms et tailles d'origine. Un `.cbz` est toujours assemblé ainsi
   et l'export crée `nom_FR.cbz` (mêmes noms et ordre d'images).
2. **1 · Analyser** (F5) : détection des bulles et lecture du texte. Gratuit avec l'OCR local. Deux bulles
   soudées l'une à l'autre reçoivent chacune leur cadre, donc leur propre traduction.
3. **Corriger les cadres** si besoin :
   - la sélection suit le **contour réel** de chaque bulle, y compris les bulles à demi transparentes au bord hérissé ; un texte libre garde un rectangle ;
   - clic pour sélectionner, glisser pour déplacer, poignées d'angle pour redimensionner ;
   - **texte penché** : poignée ronde au-dessus du cadre pour le faire pivoter (Maj : par pas de 15°), ou
     champ **Angle** de la fiche. Le texte est redressé pour la lecture, puis effacé et réécrit avec le même angle ;
   - **Dessiner** un rectangle, même grossier, autour d'une bulle oubliée : il s'ajuste à son bord. Double bulle :
     seul le côté encadré est pris, ou un cadre par bulle si le rectangle couvre les deux. Autour d'un titre ou
     d'un texte sur le dessin, le rectangle reste tel que tracé ;
   - **Fusionner** (Ctrl+M) deux cadres sélectionnés avec Ctrl+clic ;
   - **Supprimer** (Suppr) une fausse détection ;
   - **Relire** (Ctrl+R) le texte des cadres modifiés (en orange).
4. **2 · Traduire** (F7) : seules les bulles sans traduction sont envoyées, vos corrections sont gardées.
   Le bouton **Traduire** d'une fiche retraduit cette seule bulle, le reste de la page servant de contexte.
5. **Relire** dans la colonne de droite : corriger la traduction, cocher **Validée** ou **Ignorer**, changer
   si besoin le type (bulle ou texte libre) et le **Style** (Auto = gras ou italique détecté).
   **Police** : celle des Options par défaut, ou n'importe quelle autre de votre dossier de polices ou de
   l'ordinateur. **Taille** : automatique par défaut (la plus grande qui tient dans la bulle), ou celle que
   vous choisissez, respectée même si le texte déborde. Le texte est écrit au milieu du cadre ; **Position** le place en haut ou en bas, à gauche ou à droite. L'image et la liste
   défilent ensemble : faire défiler l'image amène les fiches des bulles visibles, et inversement.
   Cadre rouge = à valider, vert = validée, orange = texte à relire, violet = texte libre.
6. **Aperçu** (F6) pour voir le rendu final. **Enregistrer le projet** (Ctrl+S) pour reprendre plus tard.
7. **Exporter** (Ctrl+E) : seules les bulles validées sont remplacées.

L'aperçu et l'export affichent une **barre d'avancement** avec un bouton **Annuler**.

Raccourcis : Ctrl+O images ou .cbz, Ctrl+Maj+O dossier, F5 analyser, F7 traduire, F6 aperçu,
Ctrl+R relire, Ctrl+M fusionner, Suppr supprimer, Ctrl+Entrée tout valider, Ctrl+S enregistrer,
Ctrl+E exporter, Ctrl+plus / Ctrl+moins / Ctrl+0 zoom, Ctrl+virgule Options.
Le bouton soleil/lune en haut à droite (ou **Affichage › Thème sombre**) change de thème.

| Cadre pivoté pour un texte penché | Bouton Traduire sur chaque bulle |
|---|---|
| ![Cadre pivoté](docs/cadre-pivote.png) | ![Traduire une bulle](docs/traduire-une-bulle.png) |

### Titres et textes sur le dessin

Tracez un cadre avec **Dessiner** autour du texte, puis **Relire** : si ce n'est pas une bulle blanche, le
cadre devient un **texte libre**. L'effet d'origine est mesuré (dégradé du remplissage, couleur et épaisseur
du contour, halo), l'original est effacé, puis la traduction est écrite dans la police des titres avec le
même effet, à la même taille et dans la même casse.

En option, **Options › OCR et effacement › Textes hors bulles** demande à Claude de repérer ces textes
pendant l'analyse (une requête payante par page).

![Titre traduit avec son effet](docs/titre-avant-apres.png)

### Effacement par LaMa

Sur les fonds unis, le texte est simplement repeint de la couleur du fond. Sur les dessins, dégradés et
titres, **LaMa** (IA locale et gratuite, une à deux secondes par bulle) redessine le fond sous les lettres.
L'ancien effacement OpenCV, instantané mais flou, reste disponible dans Options.
Si le résultat ne convient pas pour une bulle, la liste **Effacement** de sa fiche force une méthode pour elle
seule : fond uni, LaMa ou OpenCV (« Auto » par défaut).

![Original, OpenCV, LaMa](docs/effacement-lama.png)

## Ce qui tourne en local, ce qui passe par une API

| Étape | Outil | Local ? |
|---|---|---|
| Détection des bulles | Détection par contours OpenCV (ovales et rectangles), ou modèle YOLO ONNX optionnel | Oui |
| Lecture du texte (OCR) | **PaddleOCR** PP-OCRv6 via ONNX Runtime (défaut), **Tesseract 5** en secours, ou Claude (vision) | PaddleOCR et Tesseract : oui. Claude : API |
| Traduction | **Claude** (défaut, `claude-opus-5-5`), **DeepL**, **Ollama** ou manuelle | Claude, DeepL : API. Ollama, manuelle : oui |
| Effacement du texte | Fond uni repeint, sinon **LaMa** (défaut) ou inpainting OpenCV | Oui |
| Écriture de la traduction | SkiaSharp, police Komika, taille ajustée à la forme de la bulle | Oui |

PaddleOCR lit aussi les lettres blanches cernées de noir et les fonds colorés, là où Tesseract échoue
souvent. Si ses modèles sont absents, Tesseract prend le relais ; de même, OpenCV remplace LaMa si son
modèle manque.

## Ligne de commande

```
autotrad analyze chapitre12/ -p ch12.json     # détecte et lit le texte (gratuit), enregistre le projet
# vérifier / corriger ch12.json, ou l'ouvrir dans l'appli
autotrad translate -p ch12.json                # traduit les bulles sans traduction (--force : toutes)
# valider (champ "Validated": true) dans le fichier ou dans l'appli
autotrad render -p ch12.json -o ch12-fr/       # réinsère les traductions validées (--all : toutes)
autotrad run chapitre12/ -o ch12-fr/           # tout d'un coup, sans relecture
```

Options : `--translator claude|deepl|ollama|manual`, `--target FR`, `--settings autre.json`,
`--fusion` (images mises bout à bout). Un `.cbz` en entrée donne un `.cbz` traduit.
La ligne de commande lit les mêmes réglages que l'appli.

## Installation depuis les sources

1. Installer le [SDK .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0).
2. Télécharger les modèles locaux (PaddleOCR, Tesseract anglais, LaMa) :
   `./tools/telecharger-modeles.ps1` (voir [models/README.md](models/README.md)).
3. *(Optionnel)* Placer un modèle YOLO de détection de bulles exporté en ONNX dans `models/bubbles.onnx`.
4. Lancer l'appli : `dotnet run --project src/AutoTrad.App`.

Sans l'appli, les clés peuvent aussi venir des variables d'environnement `ANTHROPIC_API_KEY` et
`DEEPL_API_KEY` (jamais dans un fichier du dépôt). Pour Ollama : installer https://ollama.com puis
`ollama pull qwen2.5:14b`.

### Réglages principaux (`autotrad.settings.json`)

Le fichier livré à côté de l'exe ne sert que de valeurs par défaut ; vos réglages vont dans `%APPDATA%\AutoTrad`.

- `Translator` (`claude`, `deepl`, `ollama`, `manual`), `ClaudeModel`, `ClaudeEffort`, `OllamaModel`, `OllamaEndpoint`.
- `OcrEngine` : `paddleocr` (défaut), `tesseract` ou `claude`.
- `Eraser` : `lama` (défaut) ou `opencv`.
- `Translation.Glossary`, `Translation.Context`, `Translation.TargetLanguage`.
- `TextStyle` : `FontFamily` (« Komika Text »), `FallbackFamilies`, `FontPath`, `UpperCase`, tailles min/max, contour.

## Structure du code

```
src/AutoTrad.Core    Bibliothèque : tout le pipeline (réutilisable)
  Analysis/          BubbleShape (forme de la bulle), TextStyleDetector (gras/italique), FreeText (titres), RotatedPatch
  Detection/         ContourBubbleDetector, RectangleFinder, YoloBubbleDetector, ClaudeFreeTextFinder
  Ocr/               PaddleOcrEngine, TesseractOcrEngine (+ OutlinedText), ClaudeVisionOcr, nettoyage
  Translation/       ClaudeTranslator, DeepLTranslator, OllamaTranslator, ManualTranslator
  Inpainting/        LamaTextEraser, OpenCvTextEraser
  Rendering/         TextRenderer, FontLibrary (Komika et variantes)
  Pipeline/          TranslationPipeline, AppSettings, PageStitcher (fusion), CbzArchive, SecretStore
src/AutoTrad.App     Appli de bureau Avalonia : relecture, validation, Options
src/AutoTrad.Cli     Ligne de commande pour le traitement par lot
tests/               Tests xUnit
tools/               telecharger-modeles.ps1
```

Développement : `dotnet build` puis `dotnet test`. La compilation de l'exe Windows et sa publication
sont décrites dans `.github/workflows/build-windows.yml`.

## Pistes suivantes

- Détection locale (sans Claude) des textes hors bulles avec un modèle de détection de texte.

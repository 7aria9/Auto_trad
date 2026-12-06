# Modèles locaux

Ce dossier est copié à côté de l'exécutable à la compilation. Les fichiers lourds ne sont pas versionnés.

- `tessdata/eng.traineddata` : **obligatoire** pour l'OCR anglais. Lancez `tools/telecharger-modeles.ps1`
  (ou téléchargez-le depuis https://github.com/tesseract-ocr/tessdata_best).
- `bubbles.onnx` : **optionnel**, modèle YOLO (v8/v11) de détection de bulles exporté en ONNX.
  Sans lui, une détection par contours est utilisée (efficace sur les bulles blanches classiques).

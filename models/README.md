# Modèles locaux

Ce dossier est copié à côté de l'exécutable à la compilation. Les fichiers lourds ne sont pas versionnés :
lancez `tools/telecharger-modeles.ps1` pour les télécharger (l'exe publié les contient déjà).

- `paddleocr/det.onnx` et `paddleocr/rec.onnx` : **lecture du texte par défaut**, modèles PaddleOCR
  PP-OCRv6 small (licence Apache 2.0) exécutés par ONNX Runtime. Lisent directement l'image en couleur :
  lettres blanches contourées de noir, dégradés, fonds dessinés.
- `tessdata/eng.traineddata` : Tesseract anglais (https://github.com/tesseract-ocr/tessdata_best),
  utilisé si l'on choisit « tesseract » ou si les modèles PaddleOCR sont absents.
- `lama/lama.onnx` : **effacement des lettres par défaut** sur les fonds dessinés, dégradés et titres : LaMa
  (« Large Mask inpainting », https://github.com/advimman/lama, licence Apache 2.0), export ONNX publié par
  OpenCV Zoo (https://github.com/opencv/opencv_zoo/tree/main/models/inpainting_lama, Apache 2.0). Sans lui,
  ou si l'on choisit « opencv » dans Options, l'inpainting OpenCV (instantané mais flou) est utilisé.
- `bubbles.onnx` : **optionnel**, modèle YOLO (v8/v11) de détection de bulles exporté en ONNX.
  Sans lui, une détection par contours est utilisée (efficace sur les bulles blanches classiques).

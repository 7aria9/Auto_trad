# Télécharge les modèles d'OCR locaux dans models/ :
#  - models/paddleocr/det.onnx et rec.onnx : PaddleOCR PP-OCRv6 small (Apache 2.0), lecture par défaut ;
#  - models/tessdata/eng.traineddata : Tesseract anglais (tessdata_best), lecture de secours.
# Usage (PowerShell, depuis la racine du dépôt) : ./tools/telecharger-modeles.ps1
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"   # Invoke-WebRequest est très lent avec la barre de progression
$models = Join-Path $PSScriptRoot "..\models"

# --- Tesseract ---
$tessdata = Join-Path $models "tessdata"
New-Item -ItemType Directory -Force -Path $tessdata | Out-Null
$url = "https://github.com/tesseract-ocr/tessdata_best/raw/main/eng.traineddata"
Write-Host "Téléchargement de $url ..."
Invoke-WebRequest -Uri $url -OutFile (Join-Path $tessdata "eng.traineddata")
Write-Host "OK : $tessdata\eng.traineddata"

# --- PaddleOCR ---
# Les modèles ONNX sont livrés dans le paquet Python « rapidocr » publié sur PyPI (un simple zip) :
# on le télécharge, on vérifie son empreinte et on en extrait les deux modèles.
$paddle = Join-Path $models "paddleocr"
New-Item -ItemType Directory -Force -Path $paddle | Out-Null
$wheelUrl = "https://files.pythonhosted.org/packages/59/07/203065283bba0c5e9c10af3602dc25ab3e59ee54dc2d1d22c8faeabf5ed8/rapidocr-3.10.0-py3-none-any.whl"
$wheelSha256 = "2fc34e26cd0f48514804a94f8832283039c7334076bff60768b1fed9ad068050"
$wheel = Join-Path ([System.IO.Path]::GetTempPath()) "rapidocr-3.10.0-py3-none-any.whl"
Write-Host "Téléchargement des modèles PaddleOCR ..."
Invoke-WebRequest -Uri $wheelUrl -OutFile $wheel
$hash = (Get-FileHash -Algorithm SHA256 $wheel).Hash.ToLowerInvariant()
if ($hash -ne $wheelSha256) { throw "Empreinte inattendue pour $wheel : $hash" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($wheel)
try {
    $wanted = @{ "rapidocr/models/PP-OCRv6_det_small.onnx" = "det.onnx"; "rapidocr/models/PP-OCRv6_rec_small.onnx" = "rec.onnx" }
    foreach ($entry in $zip.Entries) {
        if ($wanted.ContainsKey($entry.FullName)) {
            $target = Join-Path $paddle $wanted[$entry.FullName]
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
            Write-Host "OK : $target"
        }
    }
} finally { $zip.Dispose() }
Remove-Item $wheel
if (-not (Test-Path (Join-Path $paddle "det.onnx")) -or -not (Test-Path (Join-Path $paddle "rec.onnx"))) { throw "Modèles PaddleOCR absents du paquet." }

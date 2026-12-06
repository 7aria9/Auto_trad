# Télécharge les données d'OCR anglais de Tesseract dans models/tessdata.
# Usage (PowerShell, depuis la racine du dépôt) : ./tools/telecharger-modeles.ps1
$ErrorActionPreference = "Stop"
$dest = Join-Path $PSScriptRoot "..\models\tessdata"
New-Item -ItemType Directory -Force -Path $dest | Out-Null
$url = "https://github.com/tesseract-ocr/tessdata_best/raw/main/eng.traineddata"
Write-Host "Téléchargement de $url ..."
Invoke-WebRequest -Uri $url -OutFile (Join-Path $dest "eng.traineddata")
Write-Host "OK : $dest\eng.traineddata"

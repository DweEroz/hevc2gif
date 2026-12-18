# Compile Hevc2Gif.exe et assemble l'archive de release dans dist\Hevc2Gif-<version>.zip.
# Usage : powershell -ExecutionPolicy Bypass -File dist\package.ps1 -Version 1.0.0
# Prérequis : gifsicle.exe (portage Windows 64 bits) posé à la racine du dépôt, à côté de Hevc2Gif.cs.
param([Parameter(Mandatory = $true)][string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $PSScriptRoot 'stage'
$zip = Join-Path $PSScriptRoot "Hevc2Gif-$Version.zip"

if (-not (Test-Path (Join-Path $root 'gifsicle.exe'))) { throw "gifsicle.exe est absent de $root" }

& cmd /c "`"$(Join-Path $root 'build.bat')`""
if ($LASTEXITCODE -ne 0) { throw 'La compilation a échoué.' }

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item (Join-Path $root 'Hevc2Gif.exe') $stage
Copy-Item (Join-Path $root 'gifsicle.exe') $stage
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'LICENSE.txt')
Copy-Item (Join-Path $PSScriptRoot 'gifsicle-LICENCE.txt') $stage
Copy-Item (Join-Path $PSScriptRoot 'LISEZMOI.txt') $stage
Copy-Item (Join-Path $PSScriptRoot 'README.txt') $stage

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $stage -Recurse -Force
Write-Output "OK : $zip"

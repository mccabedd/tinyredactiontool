# 3.6.0 (M1): stages the pinned OCR engine for the build into ocr-runtime/ and writes
# dependencies/ocr-manifest.json, which TRT checks before it loads anything from it.
# Inputs (all hash-pinned in dependencies/ocr-pins.json, none fetched here):
#   dependencies/tesseract.5.2.0.nupkg  - the .NET wrapper and the x64 Tesseract/Leptonica DLLs
#   dependencies/tessdata/*.traineddata - the 17 approved tessdata_fast packs
#   dependencies/vc143-crt/*.dll        - the Visual C++ runtime TRT carries app-local
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$deps = Join-Path $PSScriptRoot 'dependencies'
$pins = Get-Content -LiteralPath (Join-Path $deps 'ocr-pins.json') -Raw | ConvertFrom-Json
function Assert-Pinned([string]$path, [string]$hash) {
    if (-not (Test-Path -LiteralPath $path)) { throw "Missing pinned OCR input: $path" }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $hash) { throw "OCR input hash mismatch: $path" }
}
$root = Join-Path $PSScriptRoot 'ocr-runtime'
if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
foreach ($sub in 'lib', 'x64', 'tessdata') { New-Item -ItemType Directory -Path (Join-Path $root $sub) -Force | Out-Null }

$package = Join-Path $deps $pins.tesseract.file
Assert-Pinned $package $pins.tesseract.sha256
$wanted = @{ 'lib/netstandard2.0/Tesseract.dll' = 'lib/Tesseract.dll'; 'x64/tesseract50.dll' = 'x64/tesseract50.dll'; 'x64/leptonica-1.82.0.dll' = 'x64/leptonica-1.82.0.dll' }
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    foreach ($entry in $zip.Entries) {
        if (-not $wanted.ContainsKey($entry.FullName)) { continue }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $root $wanted[$entry.FullName]), $true)
    }
} finally { $zip.Dispose() }
foreach ($target in $wanted.Values) { if (-not (Test-Path -LiteralPath (Join-Path $root $target))) { throw "Package entry missing: $target" } }

foreach ($p in $pins.vcRuntime.files.PSObject.Properties) {
    $source = Join-Path $deps "vc143-crt/$($p.Name)"
    Assert-Pinned $source $p.Value
    Copy-Item -LiteralPath $source -Destination (Join-Path $root "x64/$($p.Name)")
}
foreach ($p in $pins.tessdata.files.PSObject.Properties) {
    $source = Join-Path $deps "tessdata/$($p.Name).traineddata"
    Assert-Pinned $source $p.Value
    Copy-Item -LiteralPath $source -Destination (Join-Path $root "tessdata/$($p.Name).traineddata")
}

# The manifest covers everything TRT loads at run time (natives and language data, not the managed wrapper,
# which is compiled into the program).
$manifest = [ordered]@{}
foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object { $_.Directory.Name -ne 'lib' } | Sort-Object FullName) {
    $relative = $file.FullName.Substring((Resolve-Path -LiteralPath $root).Path.Length + 1).Replace('\', '/')
    $manifest[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
}
$manifest | ConvertTo-Json | Set-Content (Join-Path $deps 'ocr-manifest.json') -Encoding utf8
$size = (Get-ChildItem -LiteralPath $root -Recurse -File | Measure-Object Length -Sum).Sum
"Staged OCR runtime: $($manifest.Count) files, $size bytes."

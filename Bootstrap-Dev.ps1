$ErrorActionPreference = 'Stop'
$cache = Join-Path $PSScriptRoot 'dependencies'
New-Item -ItemType Directory -Path $cache -Force | Out-Null
function Get-PinnedFile([string]$url, [string]$destination, [string]$algorithm, [string]$hash) {
    $full = [IO.Path]::GetFullPath($destination)
    if (-not $full.StartsWith([IO.Path]::GetFullPath($cache) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid cache destination.' }
    if (Test-Path -LiteralPath $full) {
        if ((Get-FileHash -LiteralPath $full -Algorithm $algorithm).Hash -ne $hash) { throw "Cached input hash mismatch: $full" }
        return
    }
    $partial = $full + '.partial.' + [Guid]::NewGuid().ToString('N')
    try {
        Invoke-WebRequest -Uri $url -OutFile $partial
        if ((Get-FileHash -LiteralPath $partial -Algorithm $algorithm).Hash -ne $hash) { throw 'Downloaded input hash mismatch.' }
        Move-Item -LiteralPath $partial -Destination $full
    } finally { if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial } }
}
$sdk = Get-Content -LiteralPath (Join-Path $cache 'dotnet-sdk-pin.json') -Raw | ConvertFrom-Json
if ($sdk.url -ne 'https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.403/dotnet-sdk-10.0.403-win-x64.zip') { throw 'Unsupported SDK pin.' }
Get-PinnedFile $sdk.url (Join-Path $cache 'dotnet-sdk.zip') 'SHA512' $sdk.hash
Get-PinnedFile 'https://api.nuget.org/v3-flatcontainer/libvlcsharp/3.10.2/libvlcsharp.3.10.2.nupkg' (Join-Path $cache 'libvlcsharp.3.10.2.nupkg') 'SHA256' 'A7473E6D7C3595C74D3FB42BB0791053224D07B797ADCEE8C16F00E6F99BB8F9'
Get-PinnedFile 'https://api.nuget.org/v3-flatcontainer/videolan.libvlc.windows/3.0.24/videolan.libvlc.windows.3.0.24.nupkg' (Join-Path $cache 'videolan.libvlc.windows.3.0.24.nupkg') 'SHA256' '3DA3F37EE2B2B10E5C788D830A3B513658C36521EA1B0F966ED86EB69F41EF3C'
if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot '.sdk/sdk/10.0.403'))) {
    $target = Join-Path $PSScriptRoot '.sdk'
    if (Test-Path -LiteralPath $target) { throw 'Portable SDK directory is incomplete; preserve it for inspection before rebuilding the cache.' }
    Expand-Archive -LiteralPath (Join-Path $cache 'dotnet-sdk.zip') -DestinationPath $target
}
& (Join-Path $PSScriptRoot 'Stage-Native.ps1')
# 3.6.0: the OCR engine and the 17 language packs (pinned in ocr-pins.json). The Visual C++ runtime files are copied from a
# local Visual Studio 2022 install (its redistributable folder) and must match their pinned hashes.
$ocr = Get-Content -LiteralPath (Join-Path $cache 'ocr-pins.json') -Raw | ConvertFrom-Json
if ($ocr.tesseract.url -ne 'https://api.nuget.org/v3-flatcontainer/tesseract/5.2.0/tesseract.5.2.0.nupkg') { throw 'Unsupported OCR engine pin.' }
Get-PinnedFile $ocr.tesseract.url (Join-Path $cache $ocr.tesseract.file) 'SHA256' $ocr.tesseract.sha256
New-Item -ItemType Directory -Path (Join-Path $cache 'tessdata'), (Join-Path $cache 'vc143-crt') -Force | Out-Null
foreach ($p in $ocr.tessdata.files.PSObject.Properties) {
    if ($p.Name -notmatch '^[a-z_]+$') { throw 'Invalid language pin.' }
    Get-PinnedFile ("https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/$($ocr.tessdata.commit)/$($p.Name).traineddata") (Join-Path $cache "tessdata/$($p.Name).traineddata") 'SHA256' $p.Value
}
$crt = Get-ChildItem -Path "${env:ProgramFiles}\Microsoft Visual Studio\2022\*\VC\Redist\MSVC\14.44.35112\x64\Microsoft.VC143.CRT" -Directory -ErrorAction SilentlyContinue | Select-Object -First 1
foreach ($p in $ocr.vcRuntime.files.PSObject.Properties) {
    $target = Join-Path $cache "vc143-crt/$($p.Name)"
    if (-not (Test-Path -LiteralPath $target) -and $crt) { Copy-Item -LiteralPath (Join-Path $crt.FullName $p.Name) -Destination $target }
    if (-not (Test-Path -LiteralPath $target) -or (Get-FileHash -LiteralPath $target).Hash -ne $p.Value) { throw "Visual C++ runtime file missing or different: $($p.Name) (see THIRD-PARTY.md)." }
}
& (Join-Path $PSScriptRoot 'Stage-Ocr.ps1')
Write-Output 'Pinned development dependencies ready. Approved FFmpeg/FFprobe in tools/ are separate required inputs; see THIRD-PARTY.md.'

param([string]$Dotnet = 'dotnet', [string]$Wix = '.tools/wix/wix.exe')
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    $label = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    # MSI compares three numeric fields only. Stable 1.0.0 must supersede RCs.
    if ($label -match '^1\.0\.0-rc\.(\d+)$') { $version = "0.99.$($Matches[1])" }
    elseif ($label -match '^\d+\.\d+\.\d+$') { $version = $label }
    else { throw "Unknown release version $label" }
    $stage = New-Item -ItemType Directory -Path "artifacts/stage-$([guid]::NewGuid())"
    $out = New-Item -ItemType Directory -Force -Path "artifacts/$label"
    & $Dotnet publish src/Manager -c Release -r win-x64 --self-contained true -m:1 -p:UseSharedCompilation=false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $stage.FullName
    if ($LASTEXITCODE) { throw 'Publish failed' }
    $binary = Join-Path $stage.FullName '8BitDoManager.exe'
    $base = Join-Path $out.FullName "8BitDoManager-$label-win-x64"
    & $Wix build packaging/Manager.wxs -arch x64 -d "Label=$label" -d "ProductVersion=$version" -d "Binary=$binary" -pdbtype none -o "$base.msi"
    if ($LASTEXITCODE) { throw 'MSI build failed' }
    Compress-Archive -LiteralPath $binary -DestinationPath "$base-portable.zip" -CompressionLevel NoCompression -Force
    Get-FileHash -LiteralPath "$base.msi","$base-portable.zip" | ForEach-Object {
        "$($_.Hash)  $(Split-Path $_.Path -Leaf)"
    } | Set-Content (Join-Path $out.FullName 'SHA256SUMS.txt') -Encoding ascii
    Get-Content (Join-Path $out.FullName 'SHA256SUMS.txt')
} finally { Pop-Location }

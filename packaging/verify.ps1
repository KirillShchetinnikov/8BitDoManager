param([string]$Wix = '.tools/wix/wix.exe')
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
    $label = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $dir = Resolve-Path "artifacts/$label"
    $base = Join-Path $dir "8BitDoManager-$label-win-x64"
    $files = @("$base.msi", "$base-portable.zip")
    $sums = Get-Content (Join-Path $dir 'SHA256SUMS.txt')
    foreach ($file in $files) {
        $hash = (Get-FileHash -LiteralPath $file).Hash
        if ("$hash  $(Split-Path $file -Leaf)" -notin $sums) { throw "Bad SHA256: $file" }
    }
    $temp = New-Item -ItemType Directory -Path ".tools/check-$([guid]::NewGuid())"
    $xml = Join-Path $temp.FullName 'package.wxs'
    & $Wix msi decompile "$base.msi" -x $temp.FullName -o $xml
    if ($LASTEXITCODE) { throw 'MSI extraction failed' }
    $package = ([xml](Get-Content $xml -Raw)).Wix.Package
    if ($package.Scope -ne 'perUser' -or !$package.MajorUpgrade -or
        $package.UpgradeCode -ne '{D5129010-BFE0-4F47-BB84-91AA56102839}' -or
        $package.SelectNodes('.//*[local-name()="File"]').Count -ne 1) { throw 'MSI contract changed' }
    $zip = [IO.Compression.ZipFile]::OpenRead("$base-portable.zip")
    try {
        if ($zip.Entries.Count -ne 1 -or $zip.Entries[0].FullName -cne '8BitDoManager.exe') { throw 'Unexpected ZIP contents' }
        $stream = $zip.Entries[0].Open()
        try { $hash = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
    } finally { $zip.Dispose() }
    $binary = Join-Path $temp.FullName 'File/ManagerExe'
    if ((Get-FileHash $binary).Hash -ne $hash) { throw 'MSI/ZIP mismatch' }
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($binary).ProductVersion.Split('+')[0]
    if ($version -ne $label) { throw "Wrong EXE version: $version" }
    "Verified $label MSI and portable EXE SHA256 $hash"
} finally { Pop-Location }

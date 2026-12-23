<#
.SYNOPSIS
  Zips the contents of device\extension (manifest.json at the zip root) into dist\.
.DESCRIPTION
  Without -ForStore the manifest keeps its "key", so a copy loaded unpacked has the ID the agent already allows.
  With -ForStore the "key" is removed, in a temporary copy only. The repository's manifest.json is never changed.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\package-extension.ps1
  powershell -ExecutionPolicy Bypass -File scripts\package-extension.ps1 -ForStore
#>
param(
    [switch]$ForStore,
    [ValidatePattern('^(\d+\.\d+\.\d+)?$')]
    [string]$Version   # the release number, only printed: the zip is named after the version in manifest.json
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = (Get-Item (Join-Path $root 'device\extension')).FullName
$dist = Join-Path $root 'dist'
$manifestPath = Join-Path $source 'manifest.json'
$manifestVersion = (Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json).version
$suffix = ''
if ($ForStore) { $suffix = '-store' }
$zip = Join-Path $dist "dla-extension-$manifestVersion$suffix.zip"
$temp = $null

try {
    if ($ForStore) {
        $temp = Join-Path ([IO.Path]::GetTempPath()) ("dla-manifest-" + [guid]::NewGuid().ToString('N') + '.json')
        $text = [IO.File]::ReadAllText($manifestPath)
        $text = [regex]::Replace($text, '(?m)^[ \t]*"key"[ \t]*:[ \t]*"[^"]*",[ \t]*\r?\n', '')
        if (($text | ConvertFrom-Json).PSObject.Properties.Name -contains 'key') { throw 'Could not remove "key" from the manifest copy.' }
        [IO.File]::WriteAllText($temp, $text)   # UTF-8 without a byte order mark
    }

    New-Item -ItemType Directory -Force $dist | Out-Null
    if (Test-Path $zip) { Remove-Item $zip }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($file in Get-ChildItem $source -Recurse -File -Force) {
            $name = $file.FullName.Substring($source.Length + 1).Replace('\', '/')
            if ($name -match '(^|/)(test|node_modules)/') { continue }
            if ($file.Name -like '*.md' -or $file.Name -like '*.pem' -or $file.Name -like '*.key' -or $file.Name -like '.env*') { continue }
            $from = $file.FullName
            if ($ForStore -and $name -eq 'manifest.json') { $from = $temp }
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $from, $name, 'Optimal') | Out-Null
        }
    }
    finally { $archive.Dispose() }

    Write-Host "Created $zip"
    if ($Version) { Write-Host "Release $Version, extension $manifestVersion" }
}
finally {
    if ($temp -and (Test-Path $temp)) { Remove-Item $temp }
}

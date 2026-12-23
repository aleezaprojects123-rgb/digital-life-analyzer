<#
.SYNOPSIS
  Builds dist\DLA-Agent-<Version>-win-x64.zip: the Windows agent (self-contained) with the dashboard in its "ui" folder.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\package-agent.ps1 -Version 0.1.0
#>
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$frontend = Join-Path $root 'cloud\frontend'
$dist = Join-Path $root 'dist'
$zip = Join-Path $dist "DLA-Agent-$Version-win-x64.zip"
$stage = Join-Path ([IO.Path]::GetTempPath()) ("dla-agent-" + [guid]::NewGuid().ToString('N'))

function Test-ExitCode([string]$what) {
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." }
}

try {
    Push-Location $frontend
    try {
        npm ci
        Test-ExitCode 'npm ci'
        npm run build
        Test-ExitCode 'npm run build'
    }
    finally { Pop-Location }

    dotnet publish (Join-Path $root 'device\agent\Dla.Agent') -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:Version=$Version -o $stage
    Test-ExitCode 'dotnet publish'

    Copy-Item (Join-Path $frontend 'dist') (Join-Path $stage 'ui') -Recurse

    @"
Digital Life Analyzer $Version (Windows 10/11, 64-bit)

1. Unzip this whole folder somewhere you will keep it. Do not run it from inside the zip.
2. Double-click Dla.Agent.exe. The program is not signed: if Windows says "Windows protected your PC",
   click "More info", then "Run anyway".
3. Read the consent window. THIS APP TAKES SCREENSHOTS of the window in front while tracking is on.
   If you agree, tick the box and click Accept.
4. Add the browser extension. Full instructions: INSTALL.md
   https://github.com/aleezaprojects123-rgb/digital-life-analyzer/blob/main/INSTALL.md

Keep the "ui" folder next to Dla.Agent.exe: it is the dashboard.
"@ | Set-Content (Join-Path $stage 'INSTALL.txt') -Encoding UTF8

    # Entries are written one by one so that their names use "/" (Windows PowerShell's own zip tools may write "\").
    New-Item -ItemType Directory -Force $dist | Out-Null
    if (Test-Path $zip) { Remove-Item $zip }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $base = (Get-Item $stage).FullName
    $archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($file in Get-ChildItem $base -Recurse -File) {
            $name = $file.FullName.Substring($base.Length + 1).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $name, 'Optimal') | Out-Null
        }
    }
    finally { $archive.Dispose() }

    Write-Host "Created $zip"
}
finally {
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
}

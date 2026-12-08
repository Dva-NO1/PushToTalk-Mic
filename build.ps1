[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcRoot = Join-Path $projectRoot 'src'
$manifestPath = Join-Path $projectRoot 'app.manifest'
$outputExe = Join-Path $projectRoot 'PushToTalk-Mic.exe'

$cscCandidates = @(
    'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe',
    'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
)

$cscPath = $null
foreach ($candidate in $cscCandidates) {
    if (Test-Path -LiteralPath $candidate) {
        $cscPath = $candidate
        break
    }
}

if (-not $cscPath) {
    Write-Error 'Failed to locate .NET Framework 4.x csc.exe.'
    exit 1
}

if (-not (Test-Path -LiteralPath $srcRoot)) {
    Write-Error ("Source directory not found: {0}" -f $srcRoot)
    exit 1
}

if (-not (Test-Path -LiteralPath $manifestPath)) {
    Write-Error ("Application manifest not found: {0}" -f $manifestPath)
    exit 1
}

$sourceFiles = Get-ChildItem -LiteralPath $srcRoot -Filter '*.cs' -Recurse -File |
    Sort-Object -Property FullName |
    ForEach-Object { $_.FullName }

if (-not $sourceFiles -or $sourceFiles.Count -eq 0) {
    Write-Error ("No C# source files found under: {0}" -f $srcRoot)
    exit 1
}

Write-Host ("Compiler : {0}" -f $cscPath)
Write-Host ("Sources  : {0} files" -f $sourceFiles.Count)
Write-Host ("Output   : {0}" -f $outputExe)

$cscArgs = @(
    '/nologo',
    '/target:winexe',
    '/optimize+',
    '/platform:anycpu',
    '/warn:4',
    '/warnaserror+',
    '/codepage:65001',
    '/utf8output',
    ('/win32manifest:' + $manifestPath),
    ('/out:' + $outputExe),
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Runtime.Serialization.dll',
    '/r:System.Xml.dll'
) + $sourceFiles

& $cscPath $cscArgs
$exitCode = $LASTEXITCODE

if ($exitCode -ne 0) {
    Write-Host ("Build FAILED (exit code {0})." -f $exitCode) -ForegroundColor Red
    exit $exitCode
}

if (-not (Test-Path -LiteralPath $outputExe)) {
    Write-Error 'Compiler succeeded but output executable was not created.'
    exit 1
}

$fileInfo = Get-Item -LiteralPath $outputExe
$sizeKb = [Math]::Round($fileInfo.Length / 1024.0, 2)
Write-Host ("Build SUCCEEDED (exit code 0).") -ForegroundColor Green
Write-Host ("Artifact : {0}" -f $fileInfo.FullName)
Write-Host ("Size     : {0} bytes ({1} KB)" -f $fileInfo.Length, $sizeKb)
exit 0

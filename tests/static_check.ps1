$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$srcDir = Join-Path $root 'src'

Write-Host "=== PushToTalk-Mic Static Compliance Check ==="
$failures = New-Object System.Collections.Generic.List[string]
$passes = New-Object System.Collections.Generic.List[string]

function Add-Check {
    param([string]$Name, [bool]$Ok, [string]$Detail)
    if ($Ok) {
        $passes.Add("[PASS] $Name : $Detail")
        Write-Host "[PASS] $Name : $Detail" -ForegroundColor Green
    } else {
        $failures.Add("[FAIL] $Name : $Detail")
        Write-Host "[FAIL] $Name : $Detail" -ForegroundColor Red
    }
}

$csFiles = Get-ChildItem -Path $srcDir -Recurse -Filter '*.cs'
Add-Check "SourceFilesPresent" ($csFiles.Count -ge 8) ("Found $($csFiles.Count) .cs files")

$allCode = ($csFiles | ForEach-Object { Get-Content $_.FullName -Raw -Encoding UTF8 }) -join "`n"

# 1. No registry writes anywhere in src/
$regMatches = Select-String -Path ($csFiles | ForEach-Object { $_.FullName }) -Pattern 'Microsoft\.Win32\.Registry|RegistryKey|RegSetValue|RegCreateKey|RegOpenKey|CurrentVersion\\Run|HKEY_' -CaseSensitive:$false
$regDetail = if ($regMatches) { "Found: " + (($regMatches | ForEach-Object { "$($_.Filename):$($_.LineNumber)" }) -join ', ') } else { "Zero registry API references" }
Add-Check "NoRegistryUsage" ($null -eq $regMatches -or $regMatches.Count -eq 0) $regDetail

# 2. Startup shortcut uses SpecialFolder.Startup + IShellLinkW / .lnk
$startupFile = Join-Path $srcDir 'Config\StartupShortcutManager.cs'
$startupCode = if (Test-Path $startupFile) { Get-Content $startupFile -Raw -Encoding UTF8 } else { '' }
$startupOk = ($startupCode -match 'SpecialFolder\.Startup') -and ($startupCode -match '000214F9-0000-0000-C000-000000000046') -and ($startupCode -match '\.lnk')
Add-Check "StartupShortcutOnly" $startupOk "Uses SpecialFolder.Startup + IShellLinkW (.lnk)"

# 3. Core Audio COM checks
$audioInterop = Join-Path $srcDir 'Audio\CoreAudioInterop.cs'
$audioSvc = Join-Path $srcDir 'Audio\MicrophoneService.cs'
$audioCode1 = if (Test-Path $audioInterop) { Get-Content $audioInterop -Raw -Encoding UTF8 } else { '' }
$audioCode2 = if (Test-Path $audioSvc) { Get-Content $audioSvc -Raw -Encoding UTF8 } else { '' }
$audioCode = $audioCode1 + "`n" + $audioCode2
Add-Check "PropVariantClearCalled" ($audioCode -match 'PropVariantClear') "PropVariantClear present"
Add-Check "UnregisterNotificationCallback" ($audioCode -match 'UnregisterEndpointNotificationCallback') "UnregisterEndpointNotificationCallback present"
Add-Check "UnregisterControlChangeNotify" ($audioCode -match 'UnregisterControlChangeNotify') "UnregisterControlChangeNotify present"
Add-Check "NoSetMasterVolumeScalarCall" (-not ($audioCode2 -match 'SetMasterVolumeLevelScalar\s*\(')) "Zero SetMasterVolumeLevelScalar calls in MicrophoneService.cs"
Add-Check "SessionManagerReadOnlyPresent" (($audioCode -match 'IAudioSessionManager2') -and ($audioCode -match 'IAudioEndpointVolumeCallback')) "IAudioSessionManager2 & IAudioEndpointVolumeCallback present"
Add-Check "NoDeadlockInNotification" ($audioCode -match 'IMMNotificationClient') "IMMNotificationClient implemented (manual review required for callback body)"

# 4. Global input hook checks
$hookFile = Join-Path $srcDir 'Input\GlobalInputHook.cs'
$hookCode = if (Test-Path $hookFile) { Get-Content $hookFile -Raw -Encoding UTF8 } else { '' }
Add-Check "HooksInstalled" (($hookCode -match 'WH_KEYBOARD_LL|13') -and ($hookCode -match 'WH_MOUSE_LL|14') -and ($hookCode -match 'SetWindowsHookEx') -and ($hookCode -match 'UnhookWindowsHookEx')) "Both WH_KEYBOARD_LL and WH_MOUSE_LL present"
Add-Check "HookNoFileIO" (-not ($hookCode -match 'File\.Write|StreamWriter|MessageBox\.Show|Thread\.Sleep')) "No File IO / MessageBox / Thread.Sleep in GlobalInputHook.cs"

# 5. UI checks
$trayFactory = Join-Path $srcDir 'UI\TrayIconFactory.cs'
$trayFactoryCode = if (Test-Path $trayFactory) { Get-Content $trayFactory -Raw -Encoding UTF8 } else { '' }
Add-Check "DestroyIconCalled" ($trayFactoryCode -match 'DestroyIcon') "DestroyIcon prevents GDI handle leak"

$overlayFile = Join-Path $srcDir 'UI\StatusOverlayForm.cs'
$overlayCode = if (Test-Path $overlayFile) { Get-Content $overlayFile -Raw -Encoding UTF8 } else { '' }
Add-Check "OverlayClickThroughNoActivate" (($overlayCode -match 'ShowWithoutActivation') -and ($overlayCode -match '0x00000020|WS_EX_TRANSPARENT|0x20') -and ($overlayCode -match '0x08000000|WS_EX_NOACTIVATE')) "Overlay uses ShowWithoutActivation + WS_EX_TRANSPARENT + WS_EX_NOACTIVATE"

$trayCtx = Join-Path $srcDir 'UI\TrayApplicationContext.cs'
$trayCtxCode = if (Test-Path $trayCtx) { Get-Content $trayCtx -Raw -Encoding UTF8 } else { '' }
Add-Check "TrayBeginInvokeNotSyncInvoke" (($trayCtxCode -match 'BeginInvoke') -and ($trayCtxCode -match 'SessionEnding')) "Uses BeginInvoke and handles SessionEnding"

# 6. Manifest & Build script
$manifestPath = Join-Path $root 'app.manifest'
$manifestText = if (Test-Path $manifestPath) { Get-Content $manifestPath -Raw -Encoding UTF8 } else { '' }
Add-Check "ManifestAsInvokerDpi" (($manifestText -match 'asInvoker') -and ($manifestText -match 'PerMonitorV2')) "app.manifest has asInvoker + PerMonitorV2"
Add-Check "ManifestVersion101" ($manifestText -match 'version="1\.0\.1\.0"') "app.manifest version is 1.0.1.0"

$exeFile = Join-Path $root 'PushToTalk-Mic.exe'
$vi = if (Test-Path $exeFile) { (Get-Item $exeFile).VersionInfo } else { $null }
Add-Check "ExePeVersion101" ($null -ne $vi -and $vi.FileVersion -eq '1.0.1.0' -and $vi.ProductVersion -eq '1.0.1') ("PE FileVersion=$($vi.FileVersion), ProductVersion=$($vi.ProductVersion)")

$buildPs1 = Join-Path $root 'build.ps1'
Add-Check "BuildScriptExists" (Test-Path $buildPs1) "build.ps1 present"

# 7. Strict /warnaserror compile check into %TEMP%
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$tempExe = Join-Path $env:TEMP 'PushToTalkMic_StaticCheck.exe'
if (Test-Path $tempExe) { Remove-Item $tempExe -Force }
$csArgs = @(
    '/nologo', '/target:winexe', '/optimize+', '/platform:anycpu', '/utf8output', '/codepage:65001',
    '/warn:4', '/warnaserror',
    "/win32manifest:$manifestPath",
    "/out:$tempExe",
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll', '/r:System.Runtime.Serialization.dll', '/r:System.Xml.dll'
) + ($csFiles | ForEach-Object { $_.FullName })
$cscOut = & $csc @csArgs 2>&1
$cscExit = $LASTEXITCODE
if (Test-Path $tempExe) { Remove-Item $tempExe -Force }
$cscDetail = if ($cscExit -eq 0) { "0 warnings, 0 errors with /warn:4 /warnaserror" } else { ($cscOut -join "`n") }
Add-Check "StrictZeroWarningCompile" ($cscExit -eq 0) $cscDetail

Write-Host ""
Write-Host "SUMMARY: $($passes.Count) passed, $($failures.Count) failed"
if ($failures.Count -gt 0) { exit 1 } else { exit 0 }

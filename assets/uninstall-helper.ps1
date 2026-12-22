param(
    [Parameter(Mandatory = $true)][string]$ListFile,
    [Parameter(Mandatory = $true)][string]$AppDir,
    [string]$DataDir = '',
    [int]$RemoveData = 0,
    [int]$ParentPid = 0
)

# Runs elevated in a separate powershell.exe after Zapret2 Auto closes. The helper is embedded
# into Zapret2Auto.exe and copied to %TEMP% by the uninstaller. It removes only paths listed
# by the app/install manifest, so unrelated files in the same folder are never touched.
$ErrorActionPreference = 'SilentlyContinue'
$AppDir = [IO.Path]::GetFullPath($AppDir).TrimEnd([IO.Path]::DirectorySeparatorChar)
if ($DataDir) { $DataDir = [IO.Path]::GetFullPath($DataDir).TrimEnd([IO.Path]::DirectorySeparatorChar) }
$ErrorFile = Join-Path $env:TEMP 'zapret2auto-uninstall-error.txt'

# Wait for the app (and its engine process) to exit.
$deadline = (Get-Date).AddSeconds(45)
while ((Get-Date) -lt $deadline) {
    if (-not (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 250
}
Start-Sleep -Milliseconds 900

# 1. Stop the WinDivert driver service and unregister it. winws2 will install it again on the
#    next launch if the program is kept and the user starts the bypass again.
$svc = Get-Service -Name WinDivert -ErrorAction SilentlyContinue
if ($svc) {
    try {
        if ($svc.Status -ne 'Stopped') { Stop-Service -Name WinDivert -Force -ErrorAction SilentlyContinue }
    } catch {}
    $until = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $until) {
        $cur = Get-Service -Name WinDivert -ErrorAction SilentlyContinue
        if (-not $cur -or $cur.Status -eq 'Stopped') { break }
        Start-Sleep -Milliseconds 250
    }
    & (Join-Path $env:SystemRoot 'System32\sc.exe') delete WinDivert 2>$null | Out-Null
    Start-Sleep -Milliseconds 600
}

# 2. Delete only files enumerated by the uninstall plan. Retry briefly because Windows can hold
#    a just-terminated executable or driver for a short moment.
$failed = 0
$removed = 0
$prefix = $AppDir + [IO.Path]::DirectorySeparatorChar
if (Test-Path -LiteralPath $ListFile) {
    foreach ($rel in @(Get-Content -LiteralPath $ListFile -Encoding UTF8)) {
        if ([string]::IsNullOrWhiteSpace($rel)) { continue }
        $relNorm = $rel.Trim().Replace('/', [IO.Path]::DirectorySeparatorChar)
        try { $target = [IO.Path]::GetFullPath((Join-Path $AppDir $relNorm)) } catch { continue }
        if (-not $target.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
        if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { continue }
        for ($try = 0; $try -lt 12; $try++) {
            try { Remove-Item -LiteralPath $target -Force -ErrorAction Stop; break } catch { Start-Sleep -Milliseconds 350 }
        }
        if (Test-Path -LiteralPath $target -PathType Leaf) { $failed++ } else { $removed++ }
    }
}

# 3. Remove empty subfolders one by one (non-recursively!), then the program folder only if it is
#    empty. Unknown files and folders in the same directory are left untouched.
$dirs = @(Get-ChildItem -LiteralPath $AppDir -Recurse -Directory -Force -ErrorAction SilentlyContinue | Sort-Object { $_.FullName.Length } -Descending)
foreach ($d in $dirs) {
    try { Remove-Item -LiteralPath $d.FullName -Force -ErrorAction SilentlyContinue } catch {}
}
$left = @(Get-ChildItem -LiteralPath $AppDir -Force -ErrorAction SilentlyContinue)
if ($left.Count -eq 0) {
    try { Remove-Item -LiteralPath $AppDir -Force -ErrorAction SilentlyContinue } catch {}
}
$appGone = -not (Test-Path -LiteralPath $AppDir)

# 4. Optional user data: %LOCALAPPDATA%\Zapret2Auto (state, logs, downloads, backups).
$dataOk = $true
$dataTried = $false
if ($RemoveData -eq 1 -and $DataDir -and (Test-Path -LiteralPath $DataDir)) {
    $dataTried = $true
    for ($try = 0; $try -lt 15; $try++) {
        try { Remove-Item -LiteralPath $DataDir -Recurse -Force -ErrorAction Stop; break } catch { Start-Sleep -Milliseconds 400 }
    }
    $dataOk = -not (Test-Path -LiteralPath $DataDir)
}

# 5. On success exit silently (the app is simply gone). If something could not be removed, show
#    a clear message with the paths and leave a small diagnostic file in %TEMP%.
$message = $null
if ($failed -gt 0 -or ($dataTried -and -not $dataOk)) {
    $lines = @('Не удалось полностью удалить Zapret2 Auto.', '')
    if ($failed -gt 0) { $lines += ('Не удалось удалить файлов: ' + $failed + '.'); $lines += ('Папка программы: ' + $AppDir); $lines += '' }
    if ($dataTried -and -not $dataOk) { $lines += ('Не удалось удалить пользовательские данные: ' + $DataDir); $lines += '' }
    $lines += 'Закройте программы, использующие эти файлы, и удалите оставшиеся папки вручную.'
    $message = $lines -join "`r`n"
} elseif (-not $appGone -and $left.Count -gt 0) {
    $message = "Файлы Zapret2 Auto удалены, но папка программы не удалена:`r`n$AppDir`r`n`r`nВ ней остались другие файлы, не входившие в установку. Они не тронуты."
}

if ($message) {
    try { Set-Content -LiteralPath $ErrorFile -Value $message -Encoding UTF8 -ErrorAction SilentlyContinue } catch {}
    try {
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.MessageBox]::Show($message, 'Zapret2 Auto', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Warning) | Out-Null
    } catch {}
}

# Clean up the temporary plan and this helper itself.
try { Remove-Item -LiteralPath $ListFile -Force -ErrorAction SilentlyContinue } catch {}
try { Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue } catch {}

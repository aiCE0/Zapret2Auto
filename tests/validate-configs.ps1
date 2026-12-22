# Validates every generated strategy config with the real winws2 --dry-run.
# Run from an elevated PowerShell: Zapret2Auto.exe has a requireAdministrator manifest.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$appDir = Join-Path $root 'dist\Zapret2Auto'
$exe = Join-Path $appDir 'Zapret2Auto.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    # Inside a release ZIP the EXE sits at the root next to build.ps1.
    $appDir = $root
    $exe = Join-Path $appDir 'Zapret2Auto.exe'
}
$engineDir = Join-Path $appDir 'engine'
$engine = Join-Path $engineDir 'winws2.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Build first: $exe not found. Run .\build.ps1 in the repository root." }
if (-not (Test-Path -LiteralPath $engine)) { throw "Engine not found: $engine" }
$running = @(Get-Process -Name winws2 -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) { throw 'winws2 is already running. Disconnect in Zapret2 Auto or close the app before validating configs.' }

# winws2 does not accept a config-file path containing spaces, so the temp configs live
# next to the engine and are passed as a relative path (the working directory is engine\).
$dumpRel = 'test-configs-' + [guid]::NewGuid().ToString('N')
$dump = Join-Path $engineDir $dumpRel
New-Item -ItemType Directory -Force -Path $dump | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)
try {
    # Quote the path explicitly: Start-Process -ArgumentList joins array items with spaces,
    # so an unquoted path containing spaces would be passed to the EXE truncated.
    $dumpArgs = '--dump-configs "' + $dump + '"'
    $proc = Start-Process -FilePath $exe -ArgumentList $dumpArgs -Wait -PassThru -WindowStyle Hidden
    if ($proc.ExitCode -ne 0) { throw "--dump-configs exited with code $($proc.ExitCode)" }
    $configs = @(Get-ChildItem -LiteralPath $dump -Filter '*.cfg' -File | Sort-Object Name)
    if ($configs.Count -eq 0) { throw 'No configs were dumped.' }
    $failed = 0
    Push-Location -LiteralPath $engineDir
    try {
        foreach ($cfg in $configs) {
            $dry = Join-Path $dump ($cfg.BaseName + '.dry.cfg')
            $text = [IO.File]::ReadAllText($cfg.FullName, $utf8) + "--dry-run`n"
            [IO.File]::WriteAllText($dry, $text, $utf8)
            $code = 1
            $output = ''
            for ($attempt = 1; $attempt -le 3; $attempt++) {
                $ErrorActionPreference = 'Continue'
                $output = & $engine ('@' + $dumpRel + '\' + $cfg.BaseName + '.dry.cfg') 2>&1 | Out-String
                $code = $LASTEXITCODE
                $ErrorActionPreference = 'Stop'
                if ($code -eq 0 -and $output -match 'command line parameters verified') { break }
                # A freshly unpacked Cygwin engine can very occasionally hit a transient Windows
                # loader failure (STATUS_DLL_INIT_FAILED) when many dry-runs are spawned quickly.
                if ($attempt -lt 3) { Start-Sleep -Milliseconds 500 }
            }
            if ($code -eq 0 -and $output -match 'command line parameters verified') {
                Write-Host ("OK   " + $cfg.Name)
            } else {
                $failed++
                Write-Host ("FAIL " + $cfg.Name + " (exit " + $code + ")")
                Write-Host ($output.Substring(0, [Math]::Min(900, $output.Length)))
            }
        }
    } finally { Pop-Location }
    if ($failed -gt 0) { throw "$failed of $($configs.Count) configs failed validation." }
    Write-Host ("OK: all " + $configs.Count + " configs passed winws2 --dry-run.")
} finally {
    $ErrorActionPreference = 'Continue'
    if (Test-Path -LiteralPath $dump) { Remove-Item -LiteralPath $dump -Recurse -Force }
}

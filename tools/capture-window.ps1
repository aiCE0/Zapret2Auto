param(
    [string]$ProcessName = 'Zapret2Auto',
    [long]$WindowHandle = 0,
    [Parameter(Mandatory = $true)][string]$OutputPath
)
# Developer helper: renders our own window into a PNG with PrintWindow (works when the window
# is covered by other windows and does not require moving the real mouse or changing focus).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ZapretWindowCapture {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
}
'@
if ($WindowHandle -ne 0) {
    $hwnd = [IntPtr]$WindowHandle
} else {
    $proc = Get-Process -Name $ProcessName -ErrorAction Stop | Where-Object { $_.MainWindowHandle -ne [IntPtr]::Zero } | Select-Object -First 1
    if (-not $proc) { throw "Окно процесса $ProcessName не найдено." }
    $hwnd = $proc.MainWindowHandle
}
$rect = New-Object ZapretWindowCapture+RECT
[void][ZapretWindowCapture]::GetWindowRect($hwnd, [ref]$rect)
$width = $rect.Right - $rect.Left
$height = $rect.Bottom - $rect.Top
$bmp = New-Object System.Drawing.Bitmap($width, $height)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
try { $ok = [ZapretWindowCapture]::PrintWindow($hwnd, $hdc, 2) }
finally { $g.ReleaseHdc($hdc); $g.Dispose() }
if (-not $ok) { $bmp.Dispose(); throw 'PrintWindow вернул false.' }
$dir = Split-Path -Parent $OutputPath
if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
$bmp.Save($OutputPath, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Host ("Captured {0} ({1}x{2})" -f $OutputPath, $width, $height)

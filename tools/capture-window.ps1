param(
    [Parameter(Mandatory = $true)][string]$ProcessName,
    [Parameter(Mandatory = $true)][string]$OutFile,
    [int]$WaitSeconds = 12
)

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class CaptureNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
}
"@

[CaptureNative]::SetProcessDPIAware() | Out-Null

$deadline = (Get-Date).AddSeconds($WaitSeconds)
$proc = $null
while ((Get-Date) -lt $deadline) {
    $proc = Get-Process -Name $ProcessName -ErrorAction SilentlyContinue |
        Where-Object { $_.MainWindowHandle -ne 0 } |
        Select-Object -First 1
    if ($proc) { break }
    Start-Sleep -Milliseconds 400
}

if (-not $proc) {
    Write-Error "No window found for process '$ProcessName' within $WaitSeconds seconds."
    exit 2
}

$hwnd = $proc.MainWindowHandle
$topmost = [IntPtr](-1)
$notTopmost = [IntPtr](-2)
$swpShow = 0x0040
$swpNoMove = 0x0002
$swpNoSize = 0x0001

[CaptureNative]::ShowWindow($hwnd, 9) | Out-Null
[CaptureNative]::SetWindowPos($hwnd, $topmost, 0, 0, 0, 0, $swpShow -bor $swpNoMove -bor $swpNoSize) | Out-Null
[CaptureNative]::BringWindowToTop($hwnd) | Out-Null
[CaptureNative]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Milliseconds 1600

$rect = New-Object CaptureNative+RECT
# DWMWA_EXTENDED_FRAME_BOUNDS = 9 gives the visible window, excluding the
# invisible resize border that GetWindowRect includes on Windows 11.
$hr = [CaptureNative]::DwmGetWindowAttribute($hwnd, 9, [ref]$rect, [System.Runtime.InteropServices.Marshal]::SizeOf($rect))
if ($hr -ne 0) {
    [CaptureNative]::GetWindowRect($hwnd, [ref]$rect) | Out-Null
}

$width = $rect.Right - $rect.Left
$height = $rect.Bottom - $rect.Top
if ($width -le 0 -or $height -le 0) {
    Write-Error "Window has invalid bounds ($width x $height)."
    exit 3
}

$bmp = New-Object System.Drawing.Bitmap $width, $height
$graphics = [System.Drawing.Graphics]::FromImage($bmp)
$graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size($width, $height)))

$dir = Split-Path $OutFile -Parent
if ($dir -and -not (Test-Path $dir)) {
    New-Item -ItemType Directory -Path $dir | Out-Null
}

$bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
$graphics.Dispose()
$bmp.Dispose()

[CaptureNative]::SetWindowPos($hwnd, $notTopmost, 0, 0, 0, 0, $swpNoMove -bor $swpNoSize) | Out-Null

Write-Output "Captured $OutFile ($width x $height)"

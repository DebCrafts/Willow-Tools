param(
    [Parameter(Mandatory = $true)][string]$OutFile,
    [int]$SettleMilliseconds = 900
)

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class DesktopCaptureNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
"@

[DesktopCaptureNative]::SetProcessDPIAware() | Out-Null
$width = [DesktopCaptureNative]::GetSystemMetrics(0)
$height = [DesktopCaptureNative]::GetSystemMetrics(1)
$vkWin = 0x5B
$vkD = 0x44
$keyUp = 0x0002

# Win+D reveals the desktop so dashboard and console windows do not cover the
# wallpaper or the desktop widgets.
[DesktopCaptureNative]::keybd_event($vkWin, 0, 0, [UIntPtr]::Zero)
[DesktopCaptureNative]::keybd_event($vkD, 0, 0, [UIntPtr]::Zero)
[DesktopCaptureNative]::keybd_event($vkD, 0, $keyUp, [UIntPtr]::Zero)
[DesktopCaptureNative]::keybd_event($vkWin, 0, $keyUp, [UIntPtr]::Zero)
Start-Sleep -Milliseconds $SettleMilliseconds

$bmp = New-Object System.Drawing.Bitmap $width, $height
$graphics = [System.Drawing.Graphics]::FromImage($bmp)
$graphics.CopyFromScreen(0, 0, 0, 0, (New-Object System.Drawing.Size($width, $height)))

$dir = Split-Path $OutFile -Parent
if ($dir -and -not (Test-Path $dir)) {
    New-Item -ItemType Directory -Path $dir | Out-Null
}

$bmp.Save($OutFile, [System.Drawing.Imaging.ImageFormat]::Png)
$graphics.Dispose()
$bmp.Dispose()

# Bring the previous windows back.
[DesktopCaptureNative]::keybd_event($vkWin, 0, 0, [UIntPtr]::Zero)
[DesktopCaptureNative]::keybd_event($vkD, 0, 0, [UIntPtr]::Zero)
[DesktopCaptureNative]::keybd_event($vkD, 0, $keyUp, [UIntPtr]::Zero)
[DesktopCaptureNative]::keybd_event($vkWin, 0, $keyUp, [UIntPtr]::Zero)

Write-Output "Captured $OutFile ($width x $height)"

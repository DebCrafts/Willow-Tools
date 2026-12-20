param(
    [string]$Version = "1.0.0-preview",
    [string]$Configuration = "Release",
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root "artifacts\WillowTools-$Version"
$installerOut = Join-Path $root "artifacts"

Write-Host "Publishing Willow Tools $Version ($Configuration) to $out" -ForegroundColor Cyan
if (Test-Path $out) {
    Remove-Item -Recurse -Force $out
}
New-Item -ItemType Directory -Path $out -Force | Out-Null

function Invoke-Publish([string]$project) {
    dotnet publish $project `
        -c $Configuration `
        -p:Platform=x64 `
        -r win-x64 `
        --self-contained false `
        --no-restore `
        -o $out
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for $project"
    }
}

# Restore once with the Release configuration and target runtime so the
# ReadyToRun crossgen2/runtime packs are available to the publish calls.
# Publish then builds each publishable project for win-x64 itself because
# MSBuild does not allow building a solution with a RuntimeIdentifier.
dotnet restore $root `
    -p:Configuration=$Configuration `
    -p:Platform=x64 `
    -r win-x64 `
    -p:SelfContained=false
if ($LASTEXITCODE -ne 0) {
    throw "dotnet restore failed"
}

dotnet build $root `
    -c $Configuration `
    -p:Platform=x64 `
    --no-restore
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed"
}

Invoke-Publish (Join-Path $root "src\WillowTools.Core\WillowTools.Core.csproj")
Invoke-Publish (Join-Path $root "src\WillowTools.UI.WinUI\WillowTools.UI.WinUI.csproj")
Invoke-Publish (Join-Path $root "tools\WillowTools.Cli\WillowTools.Cli.csproj")

# The WinUI publish flattens the native WebView2 WinRT component over Core's
# managed Microsoft.Web.WebView2.Core.dll (same file name). Images do not need
# WebView2, but GIF, video and web wallpapers do, so restore the managed
# assembly that Core was built against and fail the build if it is invalid.
$coreWebView2 = Join-Path $root "src\WillowTools.Core\bin\x64\$Configuration\net9.0-windows\win-x64\Microsoft.Web.WebView2.Core.dll"
if (-not (Test-Path $coreWebView2)) {
    $coreWebView2 = Get-ChildItem (Join-Path $root "src\WillowTools.Core\bin\x64\$Configuration") `
        -Recurse -Filter "Microsoft.Web.WebView2.Core.dll" -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $coreWebView2) {
    throw "Could not find the managed Microsoft.Web.WebView2.Core.dll in the Core build output."
}

$publishedWebView2 = Join-Path $out "Microsoft.Web.WebView2.Core.dll"
Copy-Item $coreWebView2 $publishedWebView2 -Force
try {
    $webView2Assembly = [Reflection.AssemblyName]::GetAssemblyName($publishedWebView2)
    Write-Host "Live wallpaper engine: managed WebView2 $($webView2Assembly.Version)" -ForegroundColor Green
}
catch {
    throw "The published Microsoft.Web.WebView2.Core.dll is not a managed assembly. GIF, video and web wallpapers would fail."
}

# Build the sample plugin so the plugin system is discoverable on day one.
$sampleProject = Join-Path $root "samples\WillowTools.SampleWidgetPlugin\WillowTools.SampleWidgetPlugin.csproj"
dotnet build $sampleProject -c $Configuration -p:Platform=x64 -v:q
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed for the sample widget plugin."
}

$sample = Join-Path $root "samples\WillowTools.SampleWidgetPlugin\bin\x64\$Configuration\net9.0-windows\WillowTools.SampleWidgetPlugin.dll"
if (Test-Path $sample) {
    $plugins = Join-Path $out "Plugins"
    New-Item -ItemType Directory -Path $plugins -Force | Out-Null
    Copy-Item $sample $plugins -Force
}
else {
    Write-Warning "The sample plugin DLL was not found; the portable build will not include a demo plugin."
}

# Documentation and licence travel with the app.
Copy-Item (Join-Path $root "README.md") $out -Force
Copy-Item (Join-Path $root "LICENSE") $out -Force
Copy-Item (Join-Path $root "docs\WIDGET_PLUGINS.md") $out -Force

$zip = Join-Path $installerOut "WillowTools-$Version-win-x64.zip"
if (Test-Path $zip) {
    Remove-Item $zip -Force
}
Compress-Archive -Path (Join-Path $out "*") -DestinationPath $zip -CompressionLevel Optimal
Write-Host "Portable build: $zip" -ForegroundColor Green

if (-not $SkipInstaller) {
    $iscc = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($null -eq $iscc) {
        # Inno Setup installs into versioned folders. Check every version,
        # newest first, under the common machine and per-user locations.
        $installRoots = @(
            $env:ProgramFiles,
            ${env:ProgramFiles(x86)},
            (Join-Path $env:LOCALAPPDATA "Programs")
        ) | Where-Object { $_ -and (Test-Path $_) }

        $candidates = foreach ($installRoot in $installRoots) {
            Get-ChildItem $installRoot -Directory -Filter "Inno Setup*" -ErrorAction SilentlyContinue |
                Sort-Object Name -Descending |
                ForEach-Object { Join-Path $_.FullName "ISCC.exe" }
        }

        $iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    else {
        $iscc = $iscc.Source
    }

    if ($iscc) {
        Write-Host "Building installer with $iscc" -ForegroundColor Cyan
        & $iscc "/DMyAppVersion=$Version" "/DMySourceDir=$out" (Join-Path $root "installer\WillowTools.iss")
        if ($LASTEXITCODE -ne 0) {
            throw "Inno Setup failed."
        }
    }
    else {
        Write-Warning "Inno Setup was not found. The portable zip is ready; install Inno Setup 6 or newer to build the setup exe."
    }
}

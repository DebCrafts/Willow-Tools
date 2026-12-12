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
        -o $out
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for $project"
    }
}

Invoke-Publish (Join-Path $root "src\WillowTools.Core\WillowTools.Core.csproj")
Invoke-Publish (Join-Path $root "src\WillowTools.UI.WinUI\WillowTools.UI.WinUI.csproj")
Invoke-Publish (Join-Path $root "tools\WillowTools.Cli\WillowTools.Cli.csproj")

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

# Security Policy

Willow Tools is a local-first desktop customization application. It does not run a network server or send telemetry. The dashboard and Core communicate over a local named pipe.

## Supported versions

The `master` branch and the latest 1.x release (currently **1.0.0**) receive security fixes.

## Reporting a vulnerability

Please report vulnerabilities privately through GitHub Security Advisories:

https://github.com/DebCrafts/Willow-Tools/security/advisories/new

Include a description, reproduction steps, affected version/build, and any proof-of-concept material. Do not open a public issue for an unpatched vulnerability.

## Security notes

- **Web wallpapers and gallery content** run inside WebView2 with restricted local virtual-host mappings. Treat imported HTML/CSS/JS as untrusted content.
- **Widget plugins** are .NET DLLs loaded into the Core process and have the same privileges as Willow Tools. Only install plugins from sources you trust.
- **Rainmeter skins and `.rmskin` packages** are parsed as data, but skins can reference local files and resources. Review third-party skins before importing them. Package extraction validates archive paths so files cannot escape the destination directory.
- **Desktop features** use documented Win32 APIs such as the desktop wallpaper API and taskbar window attributes. Willow Tools does not patch system files.

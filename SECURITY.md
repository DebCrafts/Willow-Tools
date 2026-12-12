# Security policy

Willow Tools is a local desktop customization app. It does not run a network
server and does not send telemetry. The dashboard and Core communicate over a
local named pipe (`WillowToolsGrpcPipe`).

## Supported versions

The `master` branch and the latest preview build receive security fixes.

## Reporting a vulnerability

Please open a private security advisory on GitHub:
https://github.com/DebCrafts/Willow-Tools/security/advisories/new

Include a description, reproduction steps, affected version/build, and any
proof-of-concept material. Please do not open a public issue for an
unpatched vulnerability.

## Scope notes

- Web wallpapers and gallery content run inside WebView2 with a restricted
  virtual-host mapping. Treat imported HTML as untrusted content.
- Widget plugins are DLLs loaded into the Core process. Only install plugins
  from sources you trust; a plugin has the same privileges as Willow Tools.
- Rainmeter skins are parsed as data, but imported skins can reference local
  files. Review third-party skins before importing them.
- The taskbar and wallpaper features call documented Win32 APIs. They do not
  patch system files.

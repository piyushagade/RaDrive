<div align="center">

<img src="RaDrive.WinUI/Assets/logo-128.png" alt="RaDrive" width="96" />

# RaDrive

**A native Windows 11 cloud storage gateway that mounts cloud drives, object storage, and NAS protocols as local Windows drive letters.**

[![Latest Release](https://img.shields.io/github/v/release/piyushagade/RaDrive?style=flat-square&logo=github)](https://github.com/piyushagade/RaDrive/releases/latest)
[![Platform](https://img.shields.io/badge/Windows-11%20%28x64%29-0078D6?style=flat-square&logo=windows)](https://github.com/piyushagade/RaDrive/releases/latest)
[![.NET 8](https://img.shields.io/static/v1?label=.NET&message=8%20%7C%20WinUI%203&color=512BD4&style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![VirusTotal](https://img.shields.io/static/v1?label=VirusTotal&message=Scanned&color=10B981&style=flat-square&logo=virustotal&logoColor=white)](https://github.com/piyushagade/RaDrive/releases/latest)
[![License](https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0.0-orange?style=flat-square)](LICENSE)

*Built natively in C# on **WinUI 3** (Windows App SDK) with Mica / Acrylic Fluent surfaces, powered by `rclone` and `WinFsp`.*

[Download Latest Release](https://github.com/piyushagade/RaDrive/releases/latest) · [Features](#features) · [Build from Source](#building-from-source) · [License](#license)

</div>

---

Map your personal cloud drives, enterprise workspaces, S3-compatible object buckets, Azure containers, NAS servers, and local directories directly to native Windows drive letters (`Z:`, `Y:`, `X:`, etc.) so you can browse, stream, edit, and save files straight from File Explorer.

---

## Download & Install

- **Installer (Recommended):** Download the latest `RaDrive-Setup-<version>-x64.exe` from [GitHub Releases](https://github.com/piyushagade/RaDrive/releases).
- **Portable ZIP:** Download `RaDrive-Portable-<version>-x64.zip`, extract, and run `RaDrive.exe`.
- **Requirements:** Windows 11 (x64) and [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0). WinFsp can be installed in one click from **Settings**.

---

## Features

### 25 Supported Storage Providers
- **Personal Cloud:** Google Drive, Microsoft OneDrive, Dropbox, MEGA, pCloud, Box, Yandex Disk.
- **Enterprise & Business:** Google Workspace (Shared Drives), Microsoft 365 (OneDrive for Business), SharePoint Document Libraries, Box Business.
- **Object Storage:** AWS S3, MinIO, Cloudflare R2, Wasabi Hot Cloud, Backblaze B2, Azure Blob Storage (Account Key or SAS URL), DigitalOcean Spaces.
- **NAS & Protocols:** WebDAV, SFTP (SSH), FTP / FTPS, Nextcloud, Synology NAS, QNAP NAS.
- **Local / Cache:** Map any local directory or network path to a dedicated drive letter via `subst`.

### Browser OAuth2 Sign-In & Enterprise Discovery
- **One-Click Browser OAuth:** Authenticate Google Drive, OneDrive, Microsoft 365, SharePoint, Dropbox, Box, and pCloud directly in your default browser — no manual token copying required.
- **Automatic Drive & Library Discovery:** Automatically lists available OneDrive drives, SharePoint document libraries, and Google Workspace Shared Drives right after sign-in.
- **Custom OAuth App Support:** Optional Client ID / Client Secret fields in Advanced OAuth Options, plus automatic preservation of refreshed tokens.

### Native Windows 11 Fluent Experience
- **WinUI 3 + Mica & Acrylic:** Native Windows 11 design with Dark / Light / System themes, selectable accent color palettes, and compact collapsible sidebar navigation.
- **System Tray Flyout:** DPI-aware Windows 11 Acrylic tray menu with live mount status, 1-click **Mount All**, **Unmount All**, **Open RaDrive**, and **Quit RaDrive**.
- **Smart Drive Letter Picker:** Automatically grays out Windows-occupied drive letters and letters already assigned to other RaDrive mounts.
- **Activity Log & Office File Locks:** Live activity history and Office (`Word`, `Excel`, `PowerPoint`) lock inspection across mounted drives, plus configurable VFS cache size and upload/download bandwidth limits.

---

## Building from Source

### Prerequisites
- Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- *(Optional)* **Inno Setup 6** (`winget install JRSoftware.InnoSetup`) to build the installer

### Build Commands

```powershell
# Build Release x64 executable
.\build.ps1

# Build and launch immediately
.\build.ps1 -Run

# Build Debug configuration
.\build.ps1 -Configuration Debug

# Build Release and package Inno Setup installer + Portable ZIP + SHA256SUMS.txt (dist\)
.\build.ps1 -Package
```

---

## Data Storage & Privacy

- **Local-First Storage:** All drive configurations, settings, logs, and rclone config files are stored locally in `%LOCALAPPDATA%\RaDrive`.
- **Zero Telemetry:** RaDrive does not collect analytics, credentials, or file metadata. All cloud traffic goes directly between your machine and your chosen storage provider.

---

## Contributing & Feedback

Bug reports, provider edge cases, feature ideas, and pull requests are welcome!
- Open an issue on [GitHub Issues](https://github.com/piyushagade/RaDrive/issues) with your Windows 11 build number (from `winver`) and reproduction steps.
- Bump `<Version>` in [Directory.Build.props](Directory.Build.props) and add a release entry in `Views/WhatsNewPage.xaml.cs` for minor and major releases.

---

## License

Copyright © 2026 Piyush Agade.

RaDrive is licensed under the **[PolyForm Noncommercial License 1.0.0](LICENSE)** (`PolyForm-Noncommercial-1.0.0`). You are free to use, inspect, build, and modify RaDrive for noncommercial purposes; commercial use, resale, or redistribution for commercial purposes is not permitted without prior permission.

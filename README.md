# GlassCopy

> Apple Liquid Glass `Ctrl+C` selection highlight overlay for Windows.

GlassCopy runs silently in your Windows system tray. Whenever you select text and press `Ctrl+C`, it wraps your copied text in a silky-smooth, irregular **Apple Liquid Glass** silhouette with optical refraction, specular highlights, diagonal light sweep, and spring physics.

## Features

- **Unified Irregular Liquid Glass Silhouette**: Automatically merges multi-line text selections into a single organic rounded-corner SVG glass shape (handling both convex and concave corners).
- **4 Apple-Inspired Glass Materials**: `Liquid Clear`, `Prism Frost`, `Aurora Glass`, and `Obsidian Rim`.
- **Silky Spring Physics**: Powered by [Motion](https://motion.dev/) (`Silky Fluid`, `Crisp Snap`, `Liquid Bounce`).
- **Scroll-to-Dismiss**: Immediately dissolves the floating glass frame when you scroll the mouse wheel.
- **Native Windows Precision**: Zero-dependency C# `CopySensor.exe` using Per-Monitor DPI Awareness v2, `AddClipboardFormatListener`, low-level hooks, and Windows UI Automation (`TextPattern`).
- **Launch at Startup**: Optional Windows startup toggle (launches silently in the system tray).

## Quick Start (Development / Source)

Requirements: Windows 10/11, Node.js 20+, built-in `.NET Framework 4.x` (`csc.exe`, preinstalled on Windows).

```powershell
npm install
npm run build
npm start
```

Or double-click `start-glasscopy.cmd` after building.

## Release Package

Download `GlassCopy-v1.0.0-win-x64.7z` from [Releases](../../releases), extract it (7-Zip / Windows 11 built-in extractor), and double-click `GlassCopy.exe` (no Node.js required).

To build the portable release zip locally:

```powershell
npm run package:win
```

## License

MIT

<div align="center">

# GlassCopy

**Apple Liquid Glass `Ctrl+C` selection highlight overlay for Windows**

**Windows 苹果液态玻璃风格 `Ctrl+C` 复制框选特效工具**

[English](#english) · [简体中文](#简体中文) · [Releases](https://github.com/Mosen50/glass-copy/releases)

</div>

---

## 简体中文

**GlassCopy** 是一款轻量、丝滑的 Windows 桌面小工具，静默驻留在系统托盘中。当你在任意应用中选中文字并按下 `Ctrl+C` 时，它会用一块 **Apple Liquid Glass（苹果液态玻璃）** 风格的不规则光框，伴随弹簧物理动效、光学边缘折射与斜向扫光，优雅地套住你成功复制的文字。

### 核心特性

- **不规则液态玻璃融合轮廓**：自动把多行起止参差不齐的文字选区融合成一整块带内外圆角的不规则 SVG 液态玻璃轮廓（同时平滑处理外凸角与内凹角）。
- **4 套液态玻璃材质**：`Liquid Clear`（纯净液态玻璃）、`Prism Frost`（棱镜色散）、`Aurora Glass`（极光通透）、`Obsidian Rim`（黑曜亮银边）。
- **丝滑弹簧物理手感**：基于 [Motion](https://motion.dev/) 调校的苹果弹簧曲线，支持 `Silky Fluid`（丝滑阻尼）、`Crisp Snap`（干脆定格）、`Liquid Bounce`（液滴回弹）。
- **滚动即消散**：鼠标滚轮一滚动，悬浮光框立刻丝滑消散，绝不悬停在原地遮挡视线。
- **原生 Windows 选区捕获**：零外部依赖的 C# 原生模块（`CopySensor.exe`），基于 Per-Monitor DPI Aware v2、`AddClipboardFormatListener`、底层钩子与 Windows UI Automation (`TextPattern`)。
- **开机自启动**：支持在面板或托盘右键一键开启开机自启（开机静默驻留系统托盘，不弹窗）。

### 下载与使用（便携版）

1. 前往 [Releases](https://github.com/Mosen50/glass-copy/releases) 下载最新的 `GlassCopy-v1.1.0-win-x64.zip`（**仅约 0.5 MB**，基于 Windows 系统自带 Edge WebView2）。
2. 解压到任意目录。
3. 双击 `GlassCopy.exe` 启动，在任意应用选中文字按下 `Ctrl+C` 即可体验；关闭设置窗口后会自动隐藏到右下角系统托盘。

### 从源码构建

环境要求：Windows 10/11、Node.js 20+、系统自带 `.NET Framework 4.x`（`csc.exe`，Windows 默认内置）。

```powershell
npm install
npm run build
npm start
```

构建便携发布包：

```powershell
npm run package:win
```

---

## English

**GlassCopy** is a silky-smooth Windows desktop utility that runs quietly in your system tray. Whenever you select text in any app and press `Ctrl+C`, it wraps your copied text in a unified irregular **Apple Liquid Glass** silhouette with optical edge refraction, specular highlights, diagonal light sweep, and spring physics.

### Features

- **Unified Irregular Liquid Glass Silhouette**: Automatically merges multi-line text selections into a single organic rounded-corner SVG glass shape (handling both convex outer corners and concave inner notches).
- **4 Apple-Inspired Glass Materials**: `Liquid Clear`, `Prism Frost`, `Aurora Glass`, and `Obsidian Rim`.
- **Silky Spring Physics**: Powered by [Motion](https://motion.dev/) with 3 tuned presets (`Silky Fluid`, `Crisp Snap`, `Liquid Bounce`).
- **Scroll-to-Dismiss**: Instantly dissolves the floating glass frame the moment you scroll the mouse wheel.
- **Native Windows Precision**: Zero-dependency C# native helper (`CopySensor.exe`) using Per-Monitor DPI Awareness v2, `AddClipboardFormatListener`, low-level hooks, and Windows UI Automation (`TextPattern`).
- **Launch at Startup**: Optional Windows startup toggle (launches silently in the system tray).

### Download & Run (Portable)

1. Download `GlassCopy-v1.1.0-win-x64.zip` (**~0.5 MB**, powered by Windows built-in Edge WebView2) from [Releases](https://github.com/Mosen50/glass-copy/releases).
2. Extract to any folder.
3. Double-click `GlassCopy.exe` (no Node.js required). Closing the studio window minimizes GlassCopy silently to the system tray.

### Build from Source

Requirements: Windows 10/11, Node.js 20+, built-in `.NET Framework 4.x` (`csc.exe`, preinstalled on Windows).

```powershell
npm install
npm run build
npm start
```

Build the portable release archive:

```powershell
npm run package:win
```

---

## License

MIT

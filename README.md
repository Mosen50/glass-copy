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

- **真实底层屏幕光学折射**：按下 `Ctrl+C` 瞬间以 < 2ms 截取选区底层画面，通过 SVG 光学透镜滤镜对真实文字与背景像素进行微折射与高饱和增透，呈现真正的 macOS Tahoe 液态玻璃质感。
- **不规则液态玻璃融合轮廓**：自动把多行起止参差不齐的文字选区融合成一整块带内外圆角的不规则 SVG 液态玻璃轮廓（同时平滑处理外凸角与内凹角）。
- **灵动岛式连按飞移**：快速连续按 `Ctrl+C` 时，「Copied」液态胶囊通过弹簧物理平滑飞移到新位置，绝不重叠闪烁。
- **4 套液态玻璃材质**：`Liquid Clear`（纯净液态玻璃）、`Prism Frost`（棱镜色散）、`Aurora Glass`（极光通透）、`Obsidian Rim`（黑曜亮银边）。
- **零提示音内核级穿透 + 交互即消散**：基于 DirectComposition + `CoreWebView2CompositionController`（无跨进程子窗口），第一下点击即 100% 穿透；鼠标点击、滚轮、`Alt+Tab` / `Ctrl+W` / `Esc` 等操作瞬间消散。
- **超轻量 0.4 MB + 开机自启**：复用 Windows 10/11 系统自带 Edge WebView2，自带专属液态玻璃图标，支持开机静默自启与二次启动唤起设置窗。

### 下载与使用（便携版）

1. 前往 [Releases](https://github.com/Mosen50/glass-copy/releases) 下载最新的 `GlassCopy-v1.2.3-win-x64.zip`（**仅约 446 KB**，基于 Windows 系统自带 Edge WebView2）。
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

- **True Optical Backdrop Refraction**: Captures the exact screen region under your selection in < 2ms on `Ctrl+C` and refracts/vibrancy-boosts the real underlying pixels through an SVG Liquid Glass lens filter.
- **Unified Irregular Liquid Glass Silhouette**: Automatically merges multi-line text selections into a single organic rounded-corner SVG glass shape (handling both convex outer corners and concave inner notches).
- **Dynamic Island-Style Morphing Pill**: On rapid consecutive `Ctrl+C` presses, the floating "Copied" pill smoothly glides between selections with spring physics—never overlapping.
- **4 Apple-Inspired Glass Materials**: `Liquid Clear`, `Prism Frost`, `Aurora Glass`, and `Obsidian Rim`.
- **Zero-HWND Kernel Click-Through & Instant Dismiss**: Powered by DirectComposition + `CoreWebView2CompositionController` (zero beep, zero swallowed first click) with instant dismiss on mouse click, wheel, or window-switch shortcuts.
- **Ultra-Lightweight (~400 KB) & Launch at Startup**: Reuses Windows 10/11 built-in Edge WebView2 with an embedded Liquid Glass app icon and single-instance window wake-up.

### Download & Run (Portable)

1. Download `GlassCopy-v1.2.3-win-x64.zip` (**~446 KB**, powered by Windows built-in Edge WebView2) from [Releases](https://github.com/Mosen50/glass-copy/releases).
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

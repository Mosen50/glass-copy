import React, { useEffect, useRef, useState } from 'react';
import { Sparkles, Power, Minus, X, Play, Layers, Zap } from 'lucide-react';
import {
  DEFAULT_SETTINGS,
  GLASS_THEMES,
  GlassCopySettings,
  GlassThemeId,
  MOTION_PRESETS,
  MotionPresetId,
} from '../shared/types';

const THEME_LIST: GlassThemeId[] = [
  'liquid-clear',
  'prism-frost',
  'aurora-glass',
  'obsidian-glass',
];

const MOTION_LIST: MotionPresetId[] = ['silky', 'snappy', 'bouncy'];

export const SettingsApp: React.FC = () => {
  const [settings, setSettings] = useState<GlassCopySettings>(DEFAULT_SETTINGS);
  const demoLine1Ref = useRef<HTMLSpanElement | null>(null);
  const demoLine2Ref = useRef<HTMLSpanElement | null>(null);

  useEffect(() => {
    const bridge = window.glassCopy;
    if (!bridge) return;

    bridge.getSettings().then((s) => {
      if (s) setSettings({ ...DEFAULT_SETTINGS, ...s });
    });

    return bridge.onSettingsChange((next) => {
      setSettings({ ...DEFAULT_SETTINGS, ...next });
    });
  }, []);

  const update = (partial: Partial<GlassCopySettings>) => {
    setSettings((prev) => ({ ...prev, ...partial }));
    window.glassCopy?.updateSettings(partial);
  };

  const handlePreviewEffect = () => {
    const rects: Array<{ x: number; y: number; w: number; h: number }> = [];
    const offsetX = window.screenX;
    const offsetY = window.screenY;

    for (const el of [demoLine1Ref.current, demoLine2Ref.current]) {
      if (!el) continue;
      const r = el.getBoundingClientRect();
      rects.push({
        x: Math.round(offsetX + r.left),
        y: Math.round(offsetY + r.top),
        w: Math.round(r.width),
        h: Math.round(r.height),
      });
    }

    const cursor =
      rects.length > 0
        ? { x: rects[0].x + rects[0].w / 2, y: rects[0].y + rects[0].h / 2 }
        : { x: Math.round(offsetX + window.innerWidth / 2), y: Math.round(offsetY + 220) };

    window.glassCopy?.triggerDemo({
      rects,
      cursor,
      text: 'Apple Liquid Glass 液态玻璃复制框选特效',
    });
  };

  return (
    <div className="studio-shell">
      <header
        className="studio-titlebar"
        onMouseDown={(e) => {
          if (e.button === 0 && !(e.target as HTMLElement).closest('button')) {
            window.glassCopy?.windowControls.startDrag?.();
          }
        }}
      >
        <div className="studio-brand">
          <div className="brand-orb">
            <Sparkles size={13} color="#ffffff" />
          </div>
          <span className="brand-title">GlassCopy</span>
          <span className="brand-badge">Liquid Glass</span>
        </div>

        <div className="window-actions">
          <button
            className="win-btn"
            title="最小化"
            onClick={() => window.glassCopy?.windowControls.minimize()}
          >
            <Minus size={14} />
          </button>
          <button
            className="win-btn close"
            title="隐藏到系统托盘"
            onClick={() => window.glassCopy?.windowControls.close()}
          >
            <X size={14} />
          </button>
        </div>
      </header>

      <main className="studio-body">
        {/* Left Column: Glass Material + Spring Motion */}
        <div className="col-stack">
          <section className="glass-panel">
            <div className="panel-header">
              <div>
                <div className="panel-title">
                  <Layers size={14} color="#7dd3fc" />
                  液态玻璃材质
                </div>
                <div className="panel-sub">点击即可实时预览</div>
              </div>
              <button
                className={`status-pill ${settings.enabled ? 'active' : ''}`}
                onClick={() => update({ enabled: !settings.enabled })}
              >
                <span className="status-dot" />
                {settings.enabled ? '监听中' : '已暂停'}
              </button>
            </div>

            <div className="theme-grid">
              {THEME_LIST.map((id) => {
                const t = GLASS_THEMES[id];
                const selected = settings.theme === id;
                return (
                  <button
                    key={id}
                    className={`theme-card ${selected ? 'selected' : ''}`}
                    onClick={() => {
                      update({ theme: id });
                      setTimeout(handlePreviewEffect, 40);
                    }}
                  >
                    <div className="theme-swatches">
                      {t.previewSwatches.map((hex, i) => (
                        <span
                          key={i}
                          className="swatch-dot"
                          style={{ background: hex }}
                        />
                      ))}
                    </div>
                    <div className="theme-name">{t.name}</div>
                    <div className="theme-desc">{t.subtitle}</div>
                  </button>
                );
              })}
            </div>
          </section>

          <section className="glass-panel">
            <div className="panel-header">
              <div className="panel-title">
                <Zap size={14} color="#c084fc" />
                弹簧手感
              </div>
            </div>

            <div className="motion-row">
              {MOTION_LIST.map((id) => {
                const m = MOTION_PRESETS[id];
                return (
                  <button
                    key={id}
                    className={`motion-btn ${settings.motionPreset === id ? 'selected' : ''}`}
                    onClick={() => {
                      update({ motionPreset: id });
                      setTimeout(handlePreviewEffect, 40);
                    }}
                  >
                    <div className="motion-name">{m.name}</div>
                    <div className="motion-sub">{m.subtitle}</div>
                  </button>
                );
              })}
            </div>
          </section>
        </div>

        {/* Right Column: Live Sandbox + Startup Toggle */}
        <div className="col-stack">
          <section className="glass-panel">
            <div className="panel-header">
              <div>
                <div className="panel-title">
                  <Sparkles size={14} color="#34d399" />
                  Ctrl+C 体验区
                </div>
                <div className="panel-sub">选中文字按 Ctrl+C，或点按钮预览</div>
              </div>
            </div>

            <div className="sandbox-area">
              <div>
                <span ref={demoLine1Ref} className="sandbox-highlight-line">
                  选中这段文字，按下 Ctrl+C 体验 Apple Liquid Glass 框选。
                </span>
              </div>
              <div style={{ marginTop: 6, color: '#cbd5e1' }}>
                <span ref={demoLine2Ref} className="sandbox-highlight-line">
                  关闭窗口后会驻留系统托盘，全局静默生效。
                </span>
              </div>
            </div>

            <div className="action-bar">
              <button className="primary-glass-btn" onClick={handlePreviewEffect}>
                <Play size={14} fill="currentColor" />
                预览液态玻璃特效
              </button>
            </div>
          </section>

          <section className="glass-panel">
            <div className="panel-header">
              <div className="panel-title">
                <Power size={14} color="#93c5fd" />
                基础设置
              </div>
            </div>

            <div className="toggle-list">
              <div className="toggle-row">
                <div>
                  <div className="toggle-label">开机自动启动</div>
                  <div className="toggle-hint">登录 Windows 后自动静默运行在系统托盘</div>
                </div>
                <button
                  className={`switch-btn ${settings.launchAtStartup ? 'on' : ''}`}
                  onClick={() => update({ launchAtStartup: !settings.launchAtStartup })}
                >
                  <span className="switch-knob" />
                </button>
              </div>

              <div className="toggle-row">
                <div>
                  <div className="toggle-label">显示「Copied」悬浮胶囊</div>
                  <div className="toggle-hint">在选区上方显示轻盈的勾选提示与字数</div>
                </div>
                <button
                  className={`switch-btn ${settings.showBadge ? 'on' : ''}`}
                  onClick={() => update({ showBadge: !settings.showBadge })}
                >
                  <span className="switch-knob" />
                </button>
              </div>
            </div>
          </section>
        </div>
      </main>
    </div>
  );
};

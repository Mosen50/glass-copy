export type GlassThemeId =
  | 'liquid-clear'
  | 'prism-frost'
  | 'aurora-glass'
  | 'obsidian-glass';

export type MotionPresetId = 'silky' | 'snappy' | 'bouncy';

export interface Rect {
  x: number;
  y: number;
  w: number;
  h: number;
}

export interface Point {
  x: number;
  y: number;
}

export interface BackdropSnapshot {
  dataUrl: string;
  x: number;
  y: number;
  w: number;
  h: number;
}

export interface CopyEventPayload {
  type: 'copy';
  id: number;
  timestamp: number;
  source: 'uia' | 'mouse' | 'caret' | 'cursor' | 'demo';
  text: string;
  charCount: number;
  rects: Rect[];
  cursor: Point;
  monitorBounds?: Rect;
  backdrop?: BackdropSnapshot | null;
}

export interface GlassCopySettings {
  theme: GlassThemeId;
  motionPreset: MotionPresetId;
  showBadge: boolean;
  launchAtStartup: boolean;
  enabled: boolean;
}

export const DEFAULT_SETTINGS: GlassCopySettings = {
  theme: 'liquid-clear',
  motionPreset: 'silky',
  showBadge: true,
  launchAtStartup: false,
  enabled: true,
};

export interface ThemeSpec {
  id: GlassThemeId;
  name: string;
  subtitle: string;
  fillGradient: string;
  borderRim: string;
  innerSpecular: string;
  outerGlow: string;
  sheenColor: string;
  badgeBg: string;
  badgeText: string;
  badgeBorder: string;
  accentDot: string;
  previewSwatches: [string, string, string];
}

export const GLASS_THEMES: Record<GlassThemeId, ThemeSpec> = {
  'liquid-clear': {
    id: 'liquid-clear',
    name: 'Liquid Clear',
    subtitle: 'Apple Tahoe 纯净液态玻璃',
    fillGradient:
      'linear-gradient(135deg, rgba(255,255,255,0.22) 0%, rgba(215,235,255,0.08) 48%, rgba(255,255,255,0.16) 100%)',
    borderRim: 'rgba(255, 255, 255, 0.78)',
    innerSpecular:
      'inset 0 1.5px 1px rgba(255,255,255,0.85), inset 0 -1px 2px rgba(140,195,255,0.35), inset 1px 0 1px rgba(255,255,255,0.45)',
    outerGlow:
      '0 10px 30px -6px rgba(15, 23, 42, 0.28), 0 0 0 1px rgba(255,255,255,0.52), 0 0 24px rgba(147, 197, 253, 0.35)',
    sheenColor:
      'linear-gradient(108deg, transparent 0%, rgba(255,255,255,0.0) 32%, rgba(255,255,255,0.68) 49%, rgba(200,235,255,0.3) 56%, transparent 72%)',
    badgeBg:
      'linear-gradient(135deg, rgba(28, 34, 46, 0.72) 0%, rgba(16, 20, 28, 0.78) 100%)',
    badgeText: '#f8fafc',
    badgeBorder: 'rgba(255, 255, 255, 0.34)',
    accentDot: '#60a5fa',
    previewSwatches: ['#ffffff', '#bae6fd', '#60a5fa'],
  },
  'prism-frost': {
    id: 'prism-frost',
    name: 'Prism Frost',
    subtitle: '棱镜色散 · 光学边缘折射',
    fillGradient:
      'linear-gradient(130deg, rgba(165, 243, 252, 0.2) 0%, rgba(244, 180, 255, 0.14) 50%, rgba(186, 230, 253, 0.22) 100%)',
    borderRim: 'rgba(240, 249, 255, 0.85)',
    innerSpecular:
      'inset 0 1.5px 1.5px rgba(255,255,255,0.92), inset -1.5px -1.5px 2px rgba(232,121,249,0.4), inset 1.5px 0 2px rgba(56,189,248,0.45)',
    outerGlow:
      '0 12px 32px -6px rgba(15, 23, 42, 0.32), 0 0 0 1px rgba(255,255,255,0.58), -2px 0 22px rgba(56, 189, 248, 0.36), 2px 0 22px rgba(232, 121, 249, 0.32)',
    sheenColor:
      'linear-gradient(108deg, transparent 0%, rgba(56,189,248,0.2) 34%, rgba(255,255,255,0.82) 50%, rgba(232,121,249,0.28) 60%, transparent 74%)',
    badgeBg:
      'linear-gradient(135deg, rgba(24, 24, 42, 0.78) 0%, rgba(18, 22, 36, 0.84) 100%)',
    badgeText: '#ffffff',
    badgeBorder: 'rgba(224, 242, 254, 0.44)',
    accentDot: '#c084fc',
    previewSwatches: ['#38bdf8', '#e879f9', '#f8fafc'],
  },
  'aurora-glass': {
    id: 'aurora-glass',
    name: 'Aurora Glass',
    subtitle: '青绿极光 · 通透呼吸光晕',
    fillGradient:
      'linear-gradient(135deg, rgba(110, 231, 183, 0.2) 0%, rgba(56, 189, 248, 0.14) 55%, rgba(167, 243, 208, 0.18) 100%)',
    borderRim: 'rgba(209, 250, 229, 0.82)',
    innerSpecular:
      'inset 0 1.5px 1.5px rgba(236, 253, 245, 0.9), inset 0 -1.5px 2px rgba(52, 211, 153, 0.42)',
    outerGlow:
      '0 10px 30px -6px rgba(6, 78, 59, 0.3), 0 0 0 1px rgba(167, 243, 208, 0.52), 0 0 26px rgba(52, 211, 153, 0.38)',
    sheenColor:
      'linear-gradient(108deg, transparent 0%, rgba(110,231,183,0.18) 34%, rgba(255,255,255,0.75) 50%, rgba(56,189,248,0.22) 60%, transparent 74%)',
    badgeBg:
      'linear-gradient(135deg, rgba(10, 32, 34, 0.78) 0%, rgba(9, 24, 32, 0.84) 100%)',
    badgeText: '#ecfdf5',
    badgeBorder: 'rgba(110, 231, 183, 0.42)',
    accentDot: '#34d399',
    previewSwatches: ['#34d399', '#38bdf8', '#d1fae5'],
  },
  'obsidian-glass': {
    id: 'obsidian-glass',
    name: 'Obsidian Rim',
    subtitle: '深空黑曜 · 亮银高光边',
    fillGradient:
      'linear-gradient(135deg, rgba(15, 23, 42, 0.28) 0%, rgba(30, 41, 59, 0.16) 50%, rgba(15, 23, 42, 0.24) 100%)',
    borderRim: 'rgba(226, 232, 240, 0.82)',
    innerSpecular:
      'inset 0 1.5px 1px rgba(255,255,255,0.72), inset 0 -1px 1.5px rgba(148,163,184,0.35)',
    outerGlow:
      '0 14px 36px -8px rgba(0, 0, 0, 0.55), 0 0 0 1px rgba(255,255,255,0.42), 0 0 18px rgba(226, 232, 240, 0.22)',
    sheenColor:
      'linear-gradient(108deg, transparent 0%, rgba(255,255,255,0.0) 34%, rgba(255,255,255,0.58) 50%, rgba(203,213,225,0.2) 58%, transparent 72%)',
    badgeBg:
      'linear-gradient(135deg, rgba(12, 15, 22, 0.86) 0%, rgba(22, 27, 38, 0.88) 100%)',
    badgeText: '#f1f5f9',
    badgeBorder: 'rgba(255, 255, 255, 0.26)',
    accentDot: '#e2e8f0',
    previewSwatches: ['#0f172a', '#64748b', '#f8fafc'],
  },
};

export interface SpringSpec {
  id: MotionPresetId;
  name: string;
  subtitle: string;
  enter: {
    type: 'spring';
    stiffness: number;
    damping: number;
    mass: number;
  };
  exitDuration: number;
}

export const MOTION_PRESETS: Record<MotionPresetId, SpringSpec> = {
  silky: {
    id: 'silky',
    name: 'Silky Fluid',
    subtitle: '苹果级丝滑阻尼（推荐）',
    enter: { type: 'spring', stiffness: 580, damping: 34, mass: 0.62 },
    exitDuration: 0.2,
  },
  snappy: {
    id: 'snappy',
    name: 'Crisp Snap',
    subtitle: '干脆利落 · 极速定格',
    enter: { type: 'spring', stiffness: 760, damping: 40, mass: 0.52 },
    exitDuration: 0.16,
  },
  bouncy: {
    id: 'bouncy',
    name: 'Liquid Bounce',
    subtitle: '果冻回弹 · 液滴质感',
    enter: { type: 'spring', stiffness: 480, damping: 22, mass: 0.68 },
    exitDuration: 0.22,
  },
};

export interface GlassCopyBridge {
  onCopyEvent: (callback: (payload: CopyEventPayload) => void) => () => void;
  onDismiss: (callback: () => void) => () => void;
  onSettingsChange: (callback: (settings: GlassCopySettings) => void) => () => void;
  getSettings: () => Promise<GlassCopySettings>;
  updateSettings: (partial: Partial<GlassCopySettings>) => Promise<GlassCopySettings>;
  triggerDemo: (payload?: {
    rects?: Rect[];
    text?: string;
    cursor?: Point;
  }) => Promise<void>;
  windowControls: {
    minimize: () => void;
    close: () => void;
    startDrag?: () => void;
  };
}

declare global {
  interface Window {
    glassCopy?: GlassCopyBridge;
  }
}

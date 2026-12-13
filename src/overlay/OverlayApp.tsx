import React, { useEffect, useMemo, useRef, useState } from 'react';
import { AnimatePresence, motion } from 'motion/react';
import {
  CopyEventPayload,
  DEFAULT_SETTINGS,
  GLASS_THEMES,
  GlassCopySettings,
  GlassThemeId,
  MOTION_PRESETS,
  Rect,
} from '../shared/types';
import { buildIrregularGlassShapes } from './glassPath';

interface ActiveBurst {
  uid: string;
  event: CopyEventPayload;
}

interface SvgThemePalette {
  fillStart: string;
  fillMid: string;
  fillEnd: string;
  strokeOuter: string;
  strokeInner: string;
  glowColor: string;
  sheenMid: string;
  prismLeft?: string;
  prismRight?: string;
}

const SVG_PALETTES: Record<GlassThemeId, SvgThemePalette> = {
  'liquid-clear': {
    fillStart: 'rgba(255, 255, 255, 0.2)',
    fillMid: 'rgba(215, 236, 255, 0.07)',
    fillEnd: 'rgba(255, 255, 255, 0.15)',
    strokeOuter: 'rgba(255, 255, 255, 0.88)',
    strokeInner: 'rgba(255, 255, 255, 0.45)',
    glowColor: 'rgba(147, 197, 253, 0.55)',
    sheenMid: 'rgba(255, 255, 255, 0.72)',
  },
  'prism-frost': {
    fillStart: 'rgba(165, 243, 252, 0.18)',
    fillMid: 'rgba(244, 180, 255, 0.11)',
    fillEnd: 'rgba(186, 230, 253, 0.2)',
    strokeOuter: 'rgba(248, 250, 252, 0.92)',
    strokeInner: 'rgba(224, 242, 254, 0.52)',
    glowColor: 'rgba(192, 132, 252, 0.55)',
    sheenMid: 'rgba(255, 255, 255, 0.85)',
    prismLeft: 'rgba(56, 189, 248, 0.72)',
    prismRight: 'rgba(232, 121, 249, 0.68)',
  },
  'aurora-glass': {
    fillStart: 'rgba(110, 231, 183, 0.18)',
    fillMid: 'rgba(56, 189, 248, 0.11)',
    fillEnd: 'rgba(167, 243, 208, 0.17)',
    strokeOuter: 'rgba(209, 250, 229, 0.9)',
    strokeInner: 'rgba(110, 231, 183, 0.48)',
    glowColor: 'rgba(52, 211, 153, 0.55)',
    sheenMid: 'rgba(236, 253, 245, 0.78)',
  },
  'obsidian-glass': {
    fillStart: 'rgba(15, 23, 42, 0.28)',
    fillMid: 'rgba(30, 41, 59, 0.14)',
    fillEnd: 'rgba(15, 23, 42, 0.22)',
    strokeOuter: 'rgba(226, 232, 240, 0.86)',
    strokeInner: 'rgba(255, 255, 255, 0.36)',
    glowColor: 'rgba(148, 163, 184, 0.45)',
    sheenMid: 'rgba(255, 255, 255, 0.62)',
  },
};

function padRect(rect: Rect): Rect {
  const padX = Math.min(8, Math.max(4, Math.round(rect.h * 0.22)));
  const padY = Math.min(4, Math.max(2, Math.round(rect.h * 0.12)));
  return {
    x: Math.round(rect.x - padX),
    y: Math.round(rect.y - padY),
    w: Math.max(16, Math.round(rect.w + padX * 2)),
    h: Math.max(18, Math.round(rect.h + padY * 2)),
  };
}

function computeBadgePosition(
  rects: Rect[],
  cursor: { x: number; y: number },
  monitorBounds?: Rect
): { x: number; y: number } {
  const bounds: Rect =
    monitorBounds && monitorBounds.w > 80 && monitorBounds.h > 80
      ? monitorBounds
      : { x: 0, y: 0, w: window.innerWidth, h: window.innerHeight };

  const pillApproxW = 148;
  const pillApproxH = 30;

  let anchorX = cursor.x;
  let anchorY = cursor.y - 38;

  if (rects.length > 0) {
    let minY = Infinity;
    let maxY = -Infinity;
    let sumCenterX = 0;
    let topCount = 0;

    for (const r of rects) {
      if (r.y < minY) minY = r.y;
      if (r.y + r.h > maxY) maxY = r.y + r.h;
    }
    for (const r of rects) {
      if (r.y <= minY + 12) {
        sumCenterX += r.x + r.w / 2;
        topCount += 1;
      }
    }
    anchorX = topCount > 0 ? sumCenterX / topCount : rects[0].x + rects[0].w / 2;
    anchorY = minY - 38;

    if (anchorY < bounds.y + 10) {
      anchorY = maxY + 10;
    }
  }

  const minX = bounds.x + 12;
  const maxX = Math.max(minX, bounds.x + bounds.w - pillApproxW - 12);
  const minYClamp = bounds.y + 10;
  const maxYClamp = Math.max(minYClamp, bounds.y + bounds.h - pillApproxH - 10);

  const clampedX = Math.max(minX, Math.min(maxX, anchorX - pillApproxW / 2));
  const clampedY = Math.max(minYClamp, Math.min(maxYClamp, anchorY));
  return { x: Math.round(clampedX), y: Math.round(clampedY) };
}

function formatCharMeta(charCount: number, text: string): string {
  const count = charCount || text.length;
  if (count <= 0) return '';
  if (count >= 1000) {
    return `${(count / 1000).toFixed(1)}k chars`;
  }
  return `${count} 字`;
}

export const OverlayApp: React.FC = () => {
  const [settings, setSettings] = useState<GlassCopySettings>(DEFAULT_SETTINGS);
  const [burst, setBurst] = useState<ActiveBurst | null>(null);
  const clearTimerRef = useRef<number | null>(null);
  const settingsRef = useRef<GlassCopySettings>(DEFAULT_SETTINGS);

  useEffect(() => {
    settingsRef.current = settings;
  }, [settings]);

  useEffect(() => {
    const bridge = window.glassCopy;
    if (!bridge) return;

    bridge.getSettings().then((s) => {
      if (s) {
        setSettings({ ...DEFAULT_SETTINGS, ...s });
      }
    });

    const offSettings = bridge.onSettingsChange((next) => {
      setSettings({ ...DEFAULT_SETTINGS, ...next });
    });

    const offCopy = bridge.onCopyEvent((payload) => {
      const current = settingsRef.current;
      if (!current.enabled && payload.source !== 'demo') return;

      if (clearTimerRef.current !== null) {
        window.clearTimeout(clearTimerRef.current);
      }

      const uid = `${payload.id}-${Date.now()}`;
      setBurst({ uid, event: payload });

      clearTimerRef.current = window.setTimeout(() => {
        setBurst((prev) => (prev && prev.uid === uid ? null : prev));
      }, 950);
    });

    const offDismiss = bridge.onDismiss(() => {
      if (clearTimerRef.current !== null) {
        window.clearTimeout(clearTimerRef.current);
        clearTimerRef.current = null;
      }
      setBurst(null);
    });

    return () => {
      offSettings();
      offCopy();
      offDismiss();
      if (clearTimerRef.current !== null) {
        window.clearTimeout(clearTimerRef.current);
      }
    };
  }, []);

  const theme = GLASS_THEMES[settings.theme] ?? GLASS_THEMES['liquid-clear'];
  const palette = SVG_PALETTES[settings.theme] ?? SVG_PALETTES['liquid-clear'];
  const spring = MOTION_PRESETS[settings.motionPreset] ?? MOTION_PRESETS.silky;

  const paddedRects = useMemo(() => {
    if (!burst) return [];
    return burst.event.rects.slice(0, 48).map(padRect);
  }, [burst]);

  const glassShapes = useMemo(() => {
    return buildIrregularGlassShapes(paddedRects);
  }, [paddedRects]);

  const badgePos = useMemo(() => {
    if (!burst) return { x: 0, y: 0 };
    return computeBadgePosition(paddedRects, burst.event.cursor, burst.event.monitorBounds);
  }, [burst, paddedRects]);

  const svgPad = 24;
  const backdrop = burst?.event.backdrop ?? null;

  return (
    <div className="overlay-stage" aria-hidden="true">
      {/* Apple Liquid Glass SVG Optical Refraction, Backdrop Lens & Glow Filters */}
      <svg width="0" height="0" style={{ position: 'absolute' }}>
        <defs>
          {/* True optical bevel lens filter (applied strictly to outer glass rim via mask — text stays 100% sharp!) */}
          <filter id="liquid-backdrop-lens" x="-10%" y="-10%" width="120%" height="120%">
            <feGaussianBlur in="SourceGraphic" stdDeviation="0.8" result="soft" />
            <feTurbulence
              type="fractalNoise"
              baseFrequency="0.018 0.024"
              numOctaves="2"
              seed="11"
              result="lensNoise"
            />
            <feDisplacementMap
              in="soft"
              in2="lensNoise"
              scale="4.2"
              xChannelSelector="R"
              yChannelSelector="G"
              result="refracted"
            />
            <feColorMatrix in="refracted" type="saturate" values="1.45" />
          </filter>

          {/* Specular rim organic refraction */}
          <filter id="liquid-glass-refract" x="-15%" y="-15%" width="130%" height="130%">
            <feTurbulence
              type="fractalNoise"
              baseFrequency="0.015 0.022"
              numOctaves="2"
              seed="7"
              result="noise"
            />
            <feGaussianBlur in="noise" stdDeviation="1.3" result="smoothNoise" />
            <feDisplacementMap
              in="SourceGraphic"
              in2="smoothNoise"
              scale="9"
              xChannelSelector="R"
              yChannelSelector="G"
            />
          </filter>

          <filter id="liquid-glass-glow" x="-25%" y="-25%" width="150%" height="150%">
            <feDropShadow dx="0" dy="6" stdDeviation="8" floodColor="rgba(0,0,0,0.34)" />
            <feDropShadow dx="0" dy="0" stdDeviation="6" floodColor={palette.glowColor} />
          </filter>

          <linearGradient id="liquid-fill-grad" x1="0%" y1="0%" x2="100%" y2="100%">
            <stop offset="0%" stopColor={palette.fillStart} />
            <stop offset="50%" stopColor={palette.fillMid} />
            <stop offset="100%" stopColor={palette.fillEnd} />
          </linearGradient>

          <linearGradient id="liquid-sheen-grad" x1="0%" y1="0%" x2="100%" y2="18%">
            <stop offset="0%" stopColor="rgba(255,255,255,0)" />
            <stop offset="36%" stopColor="rgba(255,255,255,0)" />
            <stop offset="50%" stopColor={palette.sheenMid} />
            <stop offset="64%" stopColor="rgba(255,255,255,0)" />
            <stop offset="100%" stopColor="rgba(255,255,255,0)" />
          </linearGradient>
        </defs>
      </svg>

      {/* Irregular Liquid Glass Selection Silhouettes */}
      <AnimatePresence mode="sync">
        {burst && (
          <motion.div
            key={burst.uid}
            initial={{ opacity: 1 }}
            animate={{ opacity: 1 }}
            exit={{
              opacity: 0,
              transition: { duration: spring.exitDuration, ease: [0.4, 0, 0.2, 1] },
            }}
            style={{ position: 'fixed', inset: 0 }}
          >
            {glassShapes.map((shape, idx) => {
              const clipId = `glass-clip-${burst.uid}-${idx}`;
              const rimMaskId = `glass-rim-mask-${burst.uid}-${idx}`;
              const staggerDelay = Math.min(idx * 0.025, 0.1);
              const { x, y, w, h } = shape.bounds;
              const sheenWidth = Math.max(90, Math.round(w * 0.55));

              return (
                <motion.svg
                  key={`${burst.uid}-shape-${idx}`}
                  width={w + svgPad * 2}
                  height={h + svgPad * 2}
                  viewBox={`${-svgPad} ${-svgPad} ${w + svgPad * 2} ${h + svgPad * 2}`}
                  initial={{
                    opacity: 0,
                    scale: 1.045,
                  }}
                  animate={{
                    opacity: 1,
                    scale: 1,
                  }}
                  exit={{
                    opacity: 0,
                    scale: 0.98,
                    transition: {
                      duration: spring.exitDuration,
                      ease: [0.32, 0.72, 0, 1],
                    },
                  }}
                  transition={{
                    opacity: { duration: 0.09, delay: staggerDelay, ease: 'easeOut' },
                    scale: { ...spring.enter, delay: staggerDelay },
                  }}
                  style={{
                    position: 'absolute',
                    left: x - svgPad,
                    top: y - svgPad,
                    overflow: 'visible',
                    transformOrigin: 'center center',
                    willChange: 'transform, opacity',
                  }}
                >
                  <defs>
                    <clipPath id={clipId}>
                      <path d={shape.path} />
                    </clipPath>
                    {/* Edge-only bevel mask: refracts ONLY the outer 5px curved glass rim, keeping interior text 100% sharp */}
                    <mask id={rimMaskId}>
                      <rect x={-svgPad} y={-svgPad} width={w + svgPad * 2} height={h + svgPad * 2} fill="black" />
                      <path d={shape.path} fill="none" stroke="white" strokeWidth="10" strokeLinejoin="round" />
                    </mask>
                  </defs>

                  {/* Real underlying desktop pixels refracted ONLY along the curved glass rim */}
                  {backdrop && backdrop.dataUrl && (
                    <g clipPath={`url(#${clipId})`} mask={`url(#${rimMaskId})`}>
                      <image
                        href={backdrop.dataUrl}
                        x={backdrop.x - x}
                        y={backdrop.y - y}
                        width={backdrop.w}
                        height={backdrop.h}
                        preserveAspectRatio="none"
                        filter="url(#liquid-backdrop-lens)"
                        opacity="0.95"
                      />
                    </g>
                  )}

                  {/* Soft ambient shadow + glass body tint */}
                  <path
                    d={shape.path}
                    fill="url(#liquid-fill-grad)"
                    filter="url(#liquid-glass-glow)"
                  />

                  {/* Optical chromatic prism edge (for Prism Frost) */}
                  {palette.prismLeft && (
                    <>
                      <path
                        d={shape.path}
                        fill="none"
                        stroke={palette.prismLeft}
                        strokeWidth="1.6"
                        transform="translate(-1.2, 0)"
                        opacity="0.72"
                      />
                      <path
                        d={shape.path}
                        fill="none"
                        stroke={palette.prismRight}
                        strokeWidth="1.6"
                        transform="translate(1.2, 0)"
                        opacity="0.68"
                      />
                    </>
                  )}

                  {/* Liquid refraction edge shimmer */}
                  <path
                    d={shape.path}
                    fill="none"
                    stroke="rgba(255,255,255,0.52)"
                    strokeWidth="2.4"
                    filter="url(#liquid-glass-refract)"
                    opacity="0.72"
                  />

                  {/* Fluid diagonal light sweep clipped to the exact irregular silhouette */}
                  <g clipPath={`url(#${clipId})`}>
                    <motion.rect
                      x={-sheenWidth}
                      y={-h * 0.25}
                      width={sheenWidth}
                      height={h * 1.5}
                      fill="url(#liquid-sheen-grad)"
                      initial={{ x: -sheenWidth, opacity: 0 }}
                      animate={{ x: w + sheenWidth * 0.4, opacity: [0, 0.95, 0.95, 0] }}
                      transition={{
                        duration: 0.44,
                        delay: staggerDelay + 0.01,
                        ease: [0.22, 1, 0.36, 1],
                      }}
                    />
                  </g>

                  {/* Crisp dual-contrast specular glass rim */}
                  <path
                    d={shape.path}
                    fill="none"
                    stroke={palette.strokeOuter}
                    strokeWidth="1.4"
                    strokeLinejoin="round"
                  />
                  <path
                    d={shape.path}
                    fill="none"
                    stroke={palette.strokeInner}
                    strokeWidth="0.9"
                    transform="translate(0, 1)"
                    clipPath={`url(#${clipId})`}
                  />
                </motion.svg>
              );
            })}

            {/* Graceful Liquid Ripple if cursor-only fallback */}
            {glassShapes.length === 0 && (
              <motion.div
                className="glass-cursor-ring"
                initial={{ opacity: 0.9, scale: 0.4 }}
                animate={{ opacity: 0, scale: 2.4 }}
                transition={{ duration: 0.46, ease: [0.22, 1, 0.36, 1] }}
                style={{
                  left: burst.event.cursor.x - 18,
                  top: burst.event.cursor.y - 18,
                  width: 36,
                  height: 36,
                  border: `1.5px solid ${theme.borderRim}`,
                  boxShadow: theme.outerGlow,
                }}
              />
            )}
          </motion.div>
        )}
      </AnimatePresence>

      {/* Dynamic Island-style Single Persistent "Copied" Pill (glides smoothly on rapid Ctrl+C!) */}
      <AnimatePresence>
        {burst && settings.showBadge && (
          <motion.div
            key="glass-copied-island"
            className="glass-copied-pill"
            initial={{
              opacity: 0,
              x: badgePos.x,
              y: badgePos.y + 8,
              scale: 0.88,
              filter: 'blur(4px)',
            }}
            animate={{
              opacity: 1,
              x: badgePos.x,
              y: badgePos.y,
              scale: 1,
              filter: 'blur(0px)',
            }}
            exit={{
              opacity: 0,
              y: badgePos.y - 5,
              scale: 0.94,
              filter: 'blur(3px)',
              transition: { duration: spring.exitDuration, ease: [0.32, 0.72, 0, 1] },
            }}
            transition={{
              opacity: { duration: 0.14, ease: 'easeOut' },
              filter: { duration: 0.16, ease: 'easeOut' },
              x: spring.enter,
              y: spring.enter,
              scale: spring.enter,
            }}
            style={{
              left: 0,
              top: 0,
              background: theme.badgeBg,
              color: theme.badgeText,
              border: `1px solid ${theme.badgeBorder}`,
            }}
          >
            <span className="glass-pill-check">
              <svg width="11" height="11" viewBox="0 0 12 12" fill="none">
                <motion.path
                  key={`chk-${burst.uid}`}
                  d="M2.4 6.2L4.9 8.7L9.7 3.5"
                  stroke={theme.accentDot}
                  strokeWidth="1.9"
                  strokeLinecap="round"
                  strokeLinejoin="round"
                  initial={{ pathLength: 0, opacity: 0 }}
                  animate={{ pathLength: 1, opacity: 1 }}
                  transition={{ duration: 0.24, delay: 0.04, ease: [0.22, 1, 0.36, 1] }}
                />
              </svg>
            </span>
            <span>Copied</span>
            {formatCharMeta(burst.event.charCount, burst.event.text) && (
              <span className="glass-pill-meta">
                {formatCharMeta(burst.event.charCount, burst.event.text)}
              </span>
            )}
          </motion.div>
        )}
      </AnimatePresence>
    </div>
  );
};

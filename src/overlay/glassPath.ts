import { Rect } from '../shared/types';

export interface GlassShape {
  path: string;
  bounds: Rect;
}

interface Pt {
  x: number;
  y: number;
}

/**
 * Normalizes and bridges tiny vertical line-spacing gaps between consecutive text lines
 * so multi-line selections fuse into a single seamless irregular silhouette.
 */
function bridgeLineGaps(rects: Rect[]): Rect[] {
  if (rects.length <= 1) return rects.map((r) => ({ ...r }));

  const sorted = rects
    .map((r) => ({ ...r }))
    .sort((a, b) => a.y - b.y || a.x - b.x);

  // Snap nearly-equal left/right edges within 3px so we don't create microscopic jagged steps
  for (let i = 0; i < sorted.length; i++) {
    for (let j = i + 1; j < sorted.length; j++) {
      const a = sorted[i];
      const b = sorted[j];
      if (Math.abs(a.x - b.x) <= 3) {
        const minX = Math.min(a.x, b.x);
        a.w += a.x - minX;
        b.w += b.x - minX;
        a.x = minX;
        b.x = minX;
      }
      const aRight = a.x + a.w;
      const bRight = b.x + b.w;
      if (Math.abs(aRight - bRight) <= 3) {
        const maxRight = Math.max(aRight, bRight);
        a.w = maxRight - a.x;
        b.w = maxRight - b.x;
      }
    }
  }

  // Bridge small vertical gaps (line-height spacing up to 14px) when horizontally overlapping
  for (let i = 0; i < sorted.length; i++) {
    for (let j = i + 1; j < sorted.length; j++) {
      const top = sorted[i];
      const bot = sorted[j];
      const vGap = bot.y - (top.y + top.h);
      const hOverlap =
        Math.min(top.x + top.w, bot.x + bot.w) - Math.max(top.x, bot.x);
      if (vGap > 0 && vGap <= 14 && hOverlap >= 4) {
        const mid = Math.round(top.y + top.h + vGap / 2);
        top.h = mid - top.y + 1;
        const oldBottom = bot.y + bot.h;
        bot.y = mid - 1;
        bot.h = Math.max(4, oldBottom - bot.y);
      }
    }
  }

  return sorted;
}

/**
 * Given a list of axis-aligned rectangles, computes the exact rectilinear union contours
 * and converts each contour into a smooth rounded-corner SVG path (handling both outer
 * convex corners and inner concave notches).
 */
export function buildIrregularGlassShapes(rawRects: Rect[]): GlassShape[] {
  if (rawRects.length === 0) return [];

  const rects = bridgeLineGaps(rawRects);

  // Collect unique sorted X and Y grid coordinates
  const xsSet = new Set<number>();
  const ysSet = new Set<number>();
  for (const r of rects) {
    const x1 = Math.round(r.x);
    const y1 = Math.round(r.y);
    const x2 = Math.round(r.x + r.w);
    const y2 = Math.round(r.y + r.h);
    if (x2 <= x1 || y2 <= y1) continue;
    xsSet.add(x1);
    xsSet.add(x2);
    ysSet.add(y1);
    ysSet.add(y2);
  }

  const xs = Array.from(xsSet).sort((a, b) => a - b);
  const ys = Array.from(ysSet).sort((a, b) => a - b);
  const nx = xs.length - 1;
  const ny = ys.length - 1;
  if (nx <= 0 || ny <= 0) return [];

  // Mark occupied grid cells
  const grid: boolean[][] = Array.from({ length: ny }, () => new Array(nx).fill(false));
  for (const r of rects) {
    const x1 = Math.round(r.x);
    const y1 = Math.round(r.y);
    const x2 = Math.round(r.x + r.w);
    const y2 = Math.round(r.y + r.h);
    for (let iy = 0; iy < ny; iy++) {
      if (ys[iy] >= y1 && ys[iy + 1] <= y2) {
        for (let ix = 0; ix < nx; ix++) {
          if (xs[ix] >= x1 && xs[ix + 1] <= x2) {
            grid[iy][ix] = true;
          }
        }
      }
    }
  }

  // Extract directed boundary edges (clockwise in screen coordinates: y down, x right)
  // An occupied cell contributes an edge whenever the adjacent cell is empty:
  //   Top edge:    (x, y) -> (x+1, y)
  //   Right edge:  (x+1, y) -> (x+1, y+1)
  //   Bottom edge: (x+1, y+1) -> (x, y+1)
  //   Left edge:   (x, y+1) -> (x, y)
  const edges = new Map<string, Pt[]>();
  const addEdge = (from: Pt, to: Pt) => {
    const key = `${from.x},${from.y}`;
    const list = edges.get(key);
    if (list) list.push(to);
    else edges.set(key, [to]);
  };

  for (let iy = 0; iy < ny; iy++) {
    for (let ix = 0; ix < nx; ix++) {
      if (!grid[iy][ix]) continue;
      const x0 = xs[ix];
      const x1 = xs[ix + 1];
      const y0 = ys[iy];
      const y1 = ys[iy + 1];

      if (iy === 0 || !grid[iy - 1][ix]) addEdge({ x: x0, y: y0 }, { x: x1, y: y0 });
      if (ix === nx - 1 || !grid[iy][ix + 1]) addEdge({ x: x1, y: y0 }, { x: x1, y: y1 });
      if (iy === ny - 1 || !grid[iy + 1][ix]) addEdge({ x: x1, y: y1 }, { x: x0, y: y1 });
      if (ix === 0 || !grid[iy][ix - 1]) addEdge({ x: x0, y: y1 }, { x: x0, y: y0 });
    }
  }

  // Trace closed polygon loops
  const loops: Pt[][] = [];
  while (edges.size > 0) {
    const firstKey = edges.keys().next().value as string;
    const [sx, sy] = firstKey.split(',').map(Number);
    const start: Pt = { x: sx, y: sy };
    const loop: Pt[] = [start];

    let current = start;
    let prevDirX = 0;
    let prevDirY = 0;

    for (let guard = 0; guard < 10000; guard++) {
      const key = `${current.x},${current.y}`;
      const nextList = edges.get(key);
      if (!nextList || nextList.length === 0) break;

      // If multiple outgoing edges meet at a touching corner, prefer turning right (keep outer hull clean)
      let chosenIdx = 0;
      if (nextList.length > 1 && (prevDirX !== 0 || prevDirY !== 0)) {
        for (let k = 0; k < nextList.length; k++) {
          const dx = Math.sign(nextList[k].x - current.x);
          const dy = Math.sign(nextList[k].y - current.y);
          // 90-degree right turn in screen coords: (dx, dy) == (-prevDirY, prevDirX)
          if (dx === -prevDirY && dy === prevDirX) {
            chosenIdx = k;
            break;
          }
        }
      }

      const next = nextList.splice(chosenIdx, 1)[0];
      if (nextList.length === 0) edges.delete(key);

      prevDirX = Math.sign(next.x - current.x);
      prevDirY = Math.sign(next.y - current.y);

      if (next.x === start.x && next.y === start.y) break;
      loop.push(next);
      current = next;
    }

    const simplified = simplifyCollinear(loop);
    if (simplified.length >= 4) {
      loops.push(simplified);
    }
  }

  // Filter out interior hole loops (negative signed area in screen coords) and tiny loops
  const shapes: GlassShape[] = [];
  for (const pts of loops) {
    let signedArea2 = 0;
    for (let i = 0; i < pts.length; i++) {
      const a = pts[i];
      const b = pts[(i + 1) % pts.length];
      signedArea2 += a.x * b.y - b.x * a.y;
    }
    if (signedArea2 <= 0) continue;

    let minX = Infinity;
    let minY = Infinity;
    let maxX = -Infinity;
    let maxY = -Infinity;
    for (const p of pts) {
      if (p.x < minX) minX = p.x;
      if (p.y < minY) minY = p.y;
      if (p.x > maxX) maxX = p.x;
      if (p.y > maxY) maxY = p.y;
    }
    const w = maxX - minX;
    const h = maxY - minY;
    if (w < 6 || h < 6) continue;

    // Normalize coordinates relative to (minX, minY) so each SVG can animate around its own center
    const localPts = pts.map((p) => ({ x: p.x - minX, y: p.y - minY }));
    const path = buildRoundedPolygonPath(localPts, 10);
    shapes.push({
      path,
      bounds: { x: minX, y: minY, w, h },
    });
  }

  return shapes;
}

function simplifyCollinear(pts: Pt[]): Pt[] {
  if (pts.length <= 3) return pts;
  const out: Pt[] = [];
  const n = pts.length;
  for (let i = 0; i < n; i++) {
    const prev = pts[(i - 1 + n) % n];
    const curr = pts[i];
    const next = pts[(i + 1) % n];
    const sameX = prev.x === curr.x && curr.x === next.x;
    const sameY = prev.y === curr.y && curr.y === next.y;
    if (!sameX && !sameY) {
      out.push(curr);
    }
  }
  return out;
}

function buildRoundedPolygonPath(pts: Pt[], maxRadius: number): string {
  const n = pts.length;
  if (n < 3) return '';

  const segments: string[] = [];

  for (let i = 0; i < n; i++) {
    const prev = pts[(i - 1 + n) % n];
    const curr = pts[i];
    const next = pts[(i + 1) % n];

    const dx1 = curr.x - prev.x;
    const dy1 = curr.y - prev.y;
    const len1 = Math.hypot(dx1, dy1);

    const dx2 = next.x - curr.x;
    const dy2 = next.y - curr.y;
    const len2 = Math.hypot(dx2, dy2);

    const r = Math.min(maxRadius, len1 * 0.45, len2 * 0.45);
    const pStartX = curr.x - (dx1 / len1) * r;
    const pStartY = curr.y - (dy1 / len1) * r;
    const pEndX = curr.x + (dx2 / len2) * r;
    const pEndY = curr.y + (dy2 / len2) * r;

    if (i === 0) {
      segments.push(`M ${pStartX.toFixed(1)} ${pStartY.toFixed(1)}`);
    } else {
      segments.push(`L ${pStartX.toFixed(1)} ${pStartY.toFixed(1)}`);
    }
    segments.push(
      `Q ${curr.x.toFixed(1)} ${curr.y.toFixed(1)} ${pEndX.toFixed(1)} ${pEndY.toFixed(1)}`
    );
  }

  segments.push('Z');
  return segments.join(' ');
}

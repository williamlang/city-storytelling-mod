// Arithmetic of the drawn scroll indicator. All lengths are px.

export interface ScrollMetrics {
  scrollTop: number;
  scrollHeight: number;
  clientHeight: number;
  trackHeight: number;
  // The thumb never gets shorter than this, so it stays grabbable. Its extra
  // length comes out of its travel, which every mapping below accounts for.
  minThumb: number;
}

const clamp = (v: number, min: number, max: number) => Math.max(min, Math.min(max, v));

export function thumbHeight(m: ScrollMetrics): number {
  if (m.scrollHeight <= 0) return 0;
  const natural = (m.trackHeight * m.clientHeight) / m.scrollHeight;
  return Math.min(m.trackHeight, Math.max(m.minThumb, natural));
}

// Thumb position and length as percentages of the track, or null when there is
// nothing to scroll.
export function thumbGeometry(m: ScrollMetrics): { topPct: number; heightPct: number } | null {
  const max = m.scrollHeight - m.clientHeight;
  if (max <= 0) return null;
  const heightPct = m.trackHeight > 0
    ? (thumbHeight(m) / m.trackHeight) * 100
    : (m.clientHeight / m.scrollHeight) * 100;
  // The runtime doesn't clamp scrollTop.
  const topPct = clamp(m.scrollTop / max, 0, 1) * (100 - heightPct);
  return { topPct, heightPct };
}

// scrollTop after dragging the thumb dy px from where m.scrollTop was read.
export function dragScrollTop(m: ScrollMetrics, dy: number): number {
  const max = Math.max(0, m.scrollHeight - m.clientHeight);
  const travel = m.trackHeight - thumbHeight(m);
  const start = clamp(m.scrollTop, 0, max);
  if (travel <= 0) return start;
  return clamp(start + (dy * max) / travel, 0, max);
}

// scrollTop that centres the thumb on a press y px below the top of the track.
export function pressScrollTop(m: ScrollMetrics, y: number): number {
  const max = Math.max(0, m.scrollHeight - m.clientHeight);
  const thumb = thumbHeight(m);
  const travel = m.trackHeight - thumb;
  if (travel <= 0) return 0;
  return clamp((y - thumb / 2) / travel, 0, 1) * max;
}

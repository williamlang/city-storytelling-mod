// Keeps a dragged window grabbable: at least keep.x px of it stays on screen
// horizontally, and its header (the top keep.y px) stays between the top and
// bottom edges.
export function clampWindowPos(
  pos: { x: number; y: number },
  width: number,
  viewport: { w: number; h: number },
  keep: { x: number; y: number }
): { x: number; y: number } {
  const keepX = Math.min(keep.x, width);
  return {
    x: Math.max(keepX - width, Math.min(viewport.w - keepX, pos.x)),
    y: Math.max(0, Math.min(viewport.h - keep.y, pos.y)),
  };
}

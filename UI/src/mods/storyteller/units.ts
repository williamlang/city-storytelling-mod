// The stylesheet sizes in rem, which the game scales with screen height, while
// mouse events and getBoundingClientRect are in px. Code that does geometry
// converts with this.
export function remPx(): number {
  const size = getComputedStyle(document.documentElement).fontSize;
  const px = size.endsWith("px") ? parseFloat(size) : NaN;
  // The game's root size is 0.0925926vh, one px at 1080p.
  return px > 0 ? px : window.innerHeight / 1080;
}

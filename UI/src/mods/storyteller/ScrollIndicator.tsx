import { useEffect, useRef, useState } from "react";
import styles from "./storyteller.module.scss";
import { remPx } from "./units";
import { dragScrollTop, pressScrollTop, thumbGeometry } from "./scrollGeometry";
import type { ScrollMetrics } from "./scrollGeometry";

// Scroll indicator for any scrolling element. Coherent UI doesn't render any
// visible scrollbar — neither ::-webkit-scrollbar pseudos nor the standard
// scrollbar-color/scrollbar-width have any effect — so we draw our own
// track/thumb. Render it next to the scroller, inside a `position: relative`
// wrapper, and mount and unmount the two together.
//
// We use mouse events (not Pointer Events / setPointerCapture, which Cohtml
// 1.64 doesn't reliably support) and attach the move/up listeners to document
// for the drag's lifetime so the grab survives the cursor leaving the thin
// track.

const MIN_THUMB_REM = 24;
// Cohtml lays new content out over several frames, so one read isn't enough.
const SETTLE_FRAMES = 10;

function measure(el: HTMLElement, track: HTMLElement | null): ScrollMetrics {
  const rem = remPx();
  return {
    scrollTop: el.scrollTop,
    scrollHeight: el.scrollHeight,
    clientHeight: el.clientHeight,
    // Before the track is first drawn, estimate it: the box less 4rem at each end.
    trackHeight: track ? track.clientHeight : el.offsetHeight - 8 * rem,
    minThumb: MIN_THUMB_REM * rem,
  };
}

export function ScrollIndicator(props: {
  scrollRef: React.RefObject<HTMLElement>;
  className?: string;
}) {
  const [thumb, setThumb] = useState<{ topPct: number; heightPct: number } | null>(null);
  const trackRef = useRef<HTMLDivElement | null>(null);

  useEffect(() => {
    const el = props.scrollRef.current;
    if (!el) return;
    const read = () => {
      const next = thumbGeometry(measure(el, trackRef.current));
      setThumb((prev) =>
        prev && next && prev.topPct === next.topPct && prev.heightPct === next.heightPct
          ? prev
          : next
      );
    };
    // Reads are deferred to animation frames: Cohtml only re-lays-out once per
    // frame, so reading scrollHeight inside a mutation callback can return the
    // previous value. A burst of events shares one loop.
    let raf = 0;
    let frames = 0;
    const tick = () => {
      read();
      raf = --frames > 0 ? requestAnimationFrame(tick) : 0;
    };
    const update = () => {
      frames = SETTLE_FRAMES;
      if (!raf) raf = requestAnimationFrame(tick);
    };
    update();
    el.addEventListener("scroll", update);
    const ro = new ResizeObserver(update);
    ro.observe(el);
    // ResizeObserver only fires on size changes, but content can grow while
    // the box is already at its full height.
    const mo = new MutationObserver(update);
    mo.observe(el, { childList: true, subtree: true, characterData: true });
    return () => {
      if (raf) cancelAnimationFrame(raf);
      el.removeEventListener("scroll", update);
      ro.disconnect();
      mo.disconnect();
    };
  }, [props.scrollRef]);

  const onThumbDown = (e: React.MouseEvent) => {
    e.preventDefault();
    e.stopPropagation(); // don't let the track's click-to-jump also fire
    const el = props.scrollRef.current;
    const track = trackRef.current;
    if (!el || !track) return;
    const startY = e.clientY;
    const start = measure(el, track);
    const onMove = (ev: MouseEvent) => {
      el.scrollTop = dragScrollTop(start, ev.clientY - startY);
    };
    const onUp = () => {
      document.removeEventListener("mousemove", onMove);
      document.removeEventListener("mouseup", onUp);
    };
    document.addEventListener("mousemove", onMove);
    document.addEventListener("mouseup", onUp);
  };

  // A press on the track (outside the thumb) centres the thumb there.
  const onTrackDown = (e: React.MouseEvent) => {
    const el = props.scrollRef.current;
    const track = trackRef.current;
    if (!el || !track) return;
    const y = e.clientY - track.getBoundingClientRect().top;
    el.scrollTop = pressScrollTop(measure(el, track), y);
  };

  if (!thumb) return null;
  return (
    <div
      ref={trackRef}
      className={`${styles.scrollIndicatorTrack} ${props.className ?? ""}`}
      // Background set inline, not via the SCSS class: Cohtml drops the
      // `background` declaration on these two elements specifically (verified via
      // CDP — it computes transparent, while the same shorthand renders fine
      // elsewhere), leaving the scrollbar invisible. An inline style is honored
      // reliably.
      style={{ backgroundColor: "rgba(255, 255, 255, 0.08)" }}
      onMouseDown={onTrackDown}
    >
      <div
        className={styles.scrollIndicatorThumb}
        style={{
          top: `${thumb.topPct}%`,
          height: `${thumb.heightPct}%`,
          backgroundColor: "rgba(255, 255, 255, 0.5)",
        }}
        onMouseDown={onThumbDown}
      />
    </div>
  );
}

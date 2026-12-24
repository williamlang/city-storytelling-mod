// The game's font has no triangles or check marks, so these are SVG. Fills are
// hard-coded because `currentColor` doesn't reliably reach SVG in Cohtml, and
// the classes repeat the size because Cohtml sizes inline SVG from CSS.
import styles from "./storyteller.module.scss";

export function Caret({ open }: { open: boolean }) {
  return (
    <svg width="8" height="8" viewBox="0 0 8 8" aria-hidden="true" className={styles.caretIcon}>
      <path
        d={open ? "M0 2 L8 2 L4 7 Z" : "M2 0 L7 4 L2 8 Z"}
        fill="rgba(230, 238, 247, 0.55)"
      />
    </svg>
  );
}

export function Check() {
  return (
    <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true" className={styles.checkIcon}>
      <path
        d="M1.5 5.5 L4 8 L8.5 2"
        stroke="#ffffff"
        strokeWidth="1.8"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

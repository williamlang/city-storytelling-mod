import { describe, it, expect } from "vitest";
import { dragScrollTop, pressScrollTop, thumbGeometry } from "./scrollGeometry";

// A 100px box over 400px of content, 200px track.
const base = {
  scrollTop: 0, scrollHeight: 400, clientHeight: 100, trackHeight: 200, minThumb: 24,
};
// Content so long the minimum thumb height applies.
const long = { ...base, scrollHeight: 10000 };

describe("thumbGeometry", () => {
  it("is null when there is nothing to scroll", () => {
    expect(thumbGeometry({ ...base, scrollHeight: 100 })).toBeNull();
  });

  it("is proportional to the content", () => {
    expect(thumbGeometry({ ...base, scrollTop: 150 })).toEqual({ topPct: 37.5, heightPct: 25 });
  });

  it("ends exactly at the bottom of the track with a minimum-height thumb", () => {
    const g = thumbGeometry({ ...long, scrollTop: 9900 })!;
    expect(g.heightPct).toBe(12);
    expect(g.topPct + g.heightPct).toBe(100);
  });

  it("clamps an overshooting or negative scrollTop", () => {
    expect(thumbGeometry({ ...base, scrollTop: 999 })!.topPct).toBe(75);
    expect(thumbGeometry({ ...base, scrollTop: -50 })!.topPct).toBe(0);
  });
});

describe("dragScrollTop", () => {
  it("maps the thumb's travel to the whole scroll range, minimum height included", () => {
    // travel = 200 - 24
    expect(dragScrollTop(long, 88)).toBe(4950);
    expect(dragScrollTop(long, 176)).toBe(9900);
  });

  it("stays within the scroll range", () => {
    expect(dragScrollTop(base, 1000)).toBe(300);
    expect(dragScrollTop(base, -1000)).toBe(0);
  });
});

describe("pressScrollTop", () => {
  it("reaches both ends from a press at either end of the track", () => {
    expect(pressScrollTop(base, 200)).toBe(300);
    expect(pressScrollTop(base, 0)).toBe(0);
  });

  it("centres the thumb on the press", () => {
    expect(pressScrollTop(base, 100)).toBe(150);
  });
});

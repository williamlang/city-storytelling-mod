import { describe, it, expect } from "vitest";
import { clampWindowPos } from "./dragClamp";

const view = { w: 1920, h: 1080 };
const keep = { x: 200, y: 40 };
const clamp = (x: number, y: number, width = 640) => clampWindowPos({ x, y }, width, view, keep);

describe("clampWindowPos", () => {
  it("leaves a position on screen alone", () => {
    expect(clamp(300, 200)).toEqual({ x: 300, y: 200 });
  });

  it("keeps a strip visible at the left and right edges", () => {
    expect(clamp(-5000, 0).x).toBe(200 - 640);
    expect(clamp(5000, 0).x).toBe(1920 - 200);
  });

  it("keeps the header between the top and bottom edges", () => {
    expect(clamp(0, -300).y).toBe(0);
    expect(clamp(0, 5000).y).toBe(1040);
  });

  it("keeps a window narrower than the strip fully visible", () => {
    expect(clamp(-50, 0, 120).x).toBe(0);
    expect(clamp(5000, 0, 120).x).toBe(1800);
  });
});

import { describe, it, expect } from "vitest";
import { resolveCanonHref } from "./FileModal";

describe("resolveCanonHref", () => {
  const base = "characters/erik.md";

  it.each([
    ["magnus.md", "characters/magnus.md"],
    ["./magnus.md", "characters/magnus.md"],
    ["../places/mill.md", "places/mill.md"],
    ["places/mill.md", "places/mill.md"],
    ["characters/magnus.md", "characters/magnus.md"],
    ["canon/era.md", "canon/era.md"],
    ["/places/mill.md", "places/mill.md"],
    ["notes/a.md", "characters/notes/a.md"],
    ["../../../places/mill.md", "places/mill.md"],
    ["https://example.com/x", "https://example.com/x"],
  ])("%s", (href, expected) => {
    expect(resolveCanonHref(base, href)).toBe(expected);
  });
});

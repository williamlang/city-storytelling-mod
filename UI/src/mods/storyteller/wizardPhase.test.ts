import { describe, it, expect } from "vitest";
import { wizardPhase } from "./wizardPhase";

const idle = {
  hasSummary: false, attempted: false, quickstartAvailable: true,
  foundingRunning: false, stalled: false, setupNeeded: false, cartoExporting: false,
};

describe("wizardPhase", () => {
  it.each([
    ["form", {}],
    ["provider", { setupNeeded: true }],
    ["spatial", { cartoExporting: true }],
    ["generating", { foundingRunning: true }],
    ["generating", { attempted: true }],
    ["failed", { attempted: true, stalled: true }],
    ["generating", { attempted: true, stalled: true, foundingRunning: true }],
    ["result", { hasSummary: true }],
    ["result", { attempted: true, quickstartAvailable: false }],
    ["form", { quickstartAvailable: false }],
  ] as const)("%s for %o", (phase, state) => {
    expect(wizardPhase({ ...idle, ...state })).toBe(phase);
  });
});

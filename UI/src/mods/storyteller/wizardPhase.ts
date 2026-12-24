// Which screen the founding wizard shows. Kept apart from the component so
// every combination can be tested.

// The C# side's name for the founding run, as published in `runName`.
export const FOUNDING_RUN = "quickstart-found";

export type WizardPhase = "result" | "failed" | "generating" | "provider" | "spatial" | "form";

export function wizardPhase(s: {
  hasSummary: boolean;
  // The player submitted the form, or this wizard watched a founding run.
  attempted: boolean;
  quickstartAvailable: boolean;
  foundingRunning: boolean;
  // Long enough has passed with no founding run and no founded city.
  stalled: boolean;
  setupNeeded: boolean;
  cartoExporting: boolean;
}): WizardPhase {
  // quickstartAvailable turning false is the completion signal every provider
  // gives; the wizard_done summary is optional.
  if (s.hasSummary || (s.attempted && !s.quickstartAvailable)) return "result";
  if (s.foundingRunning) return "generating";
  if (s.attempted) return s.stalled ? "failed" : "generating";
  if (s.setupNeeded) return "provider";
  if (s.cartoExporting) return "spatial";
  return "form";
}

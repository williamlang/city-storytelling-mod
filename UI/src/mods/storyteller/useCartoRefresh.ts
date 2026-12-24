import { useEffect, useState } from "react";
import { useValue } from "cs2/api";
import { cartoExportingBinding, cartoResultBinding, refreshGeography } from "./bindings";

// State of the Refresh map button and its banner.
//
// The main thread blocks during Carto's synchronous export, so `cartoExporting`
// can flip true → false without the UI ever compositing a frame. The hook keeps
// its own pending state for instant feedback, and takes the outcome from
// `cartoResult`, which gets a new value for every finished refresh.

const MIN_HOLD_MS = 1500; // so a quick export doesn't just blink
const CONFIRM_MS = 4000;
const GIVE_UP_MS = 6000;

// "ok:<n>" or "failed:<n>"; null for anything else.
export function cartoOutcome(result: string): "ok" | "failed" | null {
  if (result.startsWith("ok:")) return "ok";
  if (result.startsWith("failed:")) return "failed";
  return null;
}

export function useCartoRefresh() {
  const exporting = useValue(cartoExportingBinding);
  const result = useValue(cartoResultBinding);
  const [press, setPress] = useState<{ resultAtPress: string; holdUntil: number } | null>(null);
  const [outcome, setOutcome] = useState<"ok" | "failed" | null>(null);

  const answered = press !== null && result !== press.resultAtPress;

  useEffect(() => {
    if (!press || !answered) return;
    const t = setTimeout(() => {
      setPress(null);
      setOutcome(cartoOutcome(result));
    }, Math.max(0, press.holdUntil - Date.now()));
    return () => clearTimeout(t);
  }, [press, answered, result]);

  // No answer and nothing running: drop the pending state and claim nothing.
  useEffect(() => {
    if (!press || answered || exporting) return;
    const t = setTimeout(() => setPress(null), GIVE_UP_MS);
    return () => clearTimeout(t);
  }, [press, answered, exporting]);

  useEffect(() => {
    if (!outcome) return;
    const t = setTimeout(() => setOutcome(null), CONFIRM_MS);
    return () => clearTimeout(t);
  }, [outcome]);

  const busy = press !== null || exporting;
  const refresh = () => {
    if (busy) return;
    setPress({ resultAtPress: result, holdUntil: Date.now() + MIN_HOLD_MS });
    setOutcome(null);
    refreshGeography();
  };

  return { busy, outcome, refresh };
}

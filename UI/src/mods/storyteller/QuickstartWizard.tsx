import { useEffect, useMemo, useRef, useState } from "react";
import { useValue } from "cs2/api";
import styles from "./storyteller.module.scss";
import { useDrag } from "./useDrag";
import { Caret, Check } from "./Glyphs";
import { ScrollIndicator } from "./ScrollIndicator";
import { FOUNDING_RUN, wizardPhase } from "./wizardPhase";
import {
  runNameBinding,
  setupNeededBinding,
  cartoExportingBinding,
  isRunningBinding,
  wizardDoneBinding,
  quickstartAvailableBinding,
  electionsAvailableBinding,
  infoloomAvailableBinding,
  customChirpsAvailableBinding,
  lastErrorBinding,
  foundCity,
  dismissQuickstart,
  submitPrompt,
} from "./bindings";
import type { WizardDone } from "./bindings";

// Quickstart founding wizard — a native config form that collects every
// founding choice with ZERO LLM calls, then fires a single one-shot
// generation when the player hits "Found my city" (see
// docs/quickstart-wizard.md §3, §7). The model is invoked exactly once, at
// the end — never between questions.
//
// The phase follows from the bindings (see wizardPhase.ts), so the harness can
// preview each state from dev/fixtures/sample-city.ts.

export const REGIONS = [
  "North America", "Europe", "Asia", "Latin America",
  "Africa", "Oceania", "Middle East",
];
export const TONES = ["grounded-realist", "dramatic", "noir", "hopeful", "satirical"];
export const MATURITY = ["cozy", "pg-13", "gritty"];
export const CAST = ["tight", "balanced", "sprawling"];

// Planned integrations still gated on their own issue. Rendered disabled so the
// form shows where they'll live, until each is wired and a detection binding
// exists. Elections (#43), InfoLoom (#31), and Custom Chirps (#19) are all
// wired now, so they're handled as real, default-on toggles gated on their
// availability bindings (see WIRED_*). Nothing is left planned-but-unwired.
// How long after submitting, and after the run ends, before the wizard says
// founding didn't happen.
export const RUN_START_TIMEOUT_MS = 5000;
export const RUN_ENDED_GRACE_MS = 1000;

const PLANNED_INTEGRATIONS: { id: string; label: string; issue: string }[] = [];

// A row of mutually-exclusive pill buttons standing in for a radio group.
// Native <input type=radio> styling is unreliable in Coherent, so we paint
// our own selectable pills.
// Opts a block with inline children into Cohtml inline layout.
const cohinline = { cohinline: "" } as Record<string, string>;

export function PillRow(props: {
  value: string;
  options: { id: string; label: string }[];
  onPick: (id: string) => void;
}) {
  return (
    <div className={styles.wizPillRow}>
      {props.options.map((o) => (
        <button
          key={o.id}
          type="button"
          className={`${styles.wizPill} ${props.value === o.id ? styles.wizPillOn : ""}`}
          onClick={() => props.onPick(o.id)}
        >
          {o.label}
        </button>
      ))}
    </div>
  );
}

export const pills = (ids: string[]) => ids.map((id) => ({ id, label: id }));

// A click-to-open dropdown built from div/button only. We can't use a native
// <select>: Cohtml doesn't implement HTMLSelectElement.options, so React's
// controlled-<select> mount path throws on `node.options.length` and takes the
// whole UI down with it. This renders the chosen value as a button and expands
// an inline list of options below it on click.
export function Dropdown(props: {
  value: string;
  options: string[];
  onPick: (value: string) => void;
}) {
  const [open, setOpen] = useState(false);
  return (
    <div className={styles.wizDropdown}>
      <button
        type="button"
        className={styles.wizDropdownHead}
        onClick={() => setOpen((v) => !v)}
      >
        <span>{props.value}</span>
        <span className={styles.wizDropdownCaret}><Caret open={open} /></span>
      </button>
      {open && (
        <div className={styles.wizDropdownList}>
          {props.options.map((o) => (
            <button
              key={o}
              type="button"
              className={`${styles.wizDropdownItem} ${o === props.value ? styles.wizDropdownItemOn : ""}`}
              onClick={() => { props.onPick(o); setOpen(false); }}
            >
              {o}
            </button>
          ))}
        </div>
      )}
    </div>
  );
}

export function QuickstartWizard({ onClose }: { onClose: () => void }) {
  const setupNeeded = useValue(setupNeededBinding);
  const cartoExporting = useValue(cartoExportingBinding);
  const isRunning = useValue(isRunningBinding);
  const runName = useValue(runNameBinding);
  const quickstartAvailable = useValue(quickstartAvailableBinding);
  const electionsAvailable = useValue(electionsAvailableBinding);
  const infoloomAvailable = useValue(infoloomAvailableBinding);
  const customChirpsAvailable = useValue(customChirpsAvailableBinding);
  const lastError = useValue(lastErrorBinding);
  const doneJson = useValue(wizardDoneBinding);
  const done = useMemo<WizardDone | null>(() => {
    if (!doneJson) return null;
    try { return JSON.parse(doneJson) as WizardDone; } catch { return null; }
  }, [doneJson]);

  // Founding lifecycle. Only the founding run counts: a chat prompt or an
  // autonomous event is "another run". The wizard_done tool gives a rich
  // summary, but the Claude Code CLI provider can't call it (and the model may
  // skip it on the API path too), so quickstartAvailable turning false also
  // means success.
  const [submitted, setSubmitted] = useState(false);
  const [sawRun, setSawRun] = useState(false);
  const [stalled, setStalled] = useState(false);
  // lastError as it was at submit: a refused run leaves it unchanged.
  const errorAtSubmit = useRef("");
  const foundingRunning = runName === FOUNDING_RUN;
  const otherRunning = isRunning && !foundingRunning;
  const attempted = submitted || sawRun;
  const waiting = attempted && !foundingRunning && !done && quickstartAvailable;
  useEffect(() => {
    if (foundingRunning) setSawRun(true);
  }, [foundingRunning]);
  // Waiting for a run to appear, or for the bindings that follow its end.
  useEffect(() => {
    setStalled(false);
    if (!waiting) return;
    const t = setTimeout(() => setStalled(true), sawRun ? RUN_ENDED_GRACE_MS : RUN_START_TIMEOUT_MS);
    return () => clearTimeout(t);
  }, [waiting, sawRun]);
  const failureError = sawRun || lastError !== errorAtSubmit.current ? lastError : "";

  // Draggable floating window (same pattern as FileModal / the panel). Header
  // is the drag handle; initial position is roughly centered on the 1920×1080
  // game canvas and sits above the panel (z-index in SCSS).
  const modalRef = useRef<HTMLDivElement | null>(null);
  const { pos, beginDrag } = useDrag();
  const onHeaderMouseDown = (e: React.MouseEvent) => {
    if ((e.target as HTMLElement).closest(`.${styles.wizClose}`)) return;
    beginDrag(e, modalRef.current);
  };
  const modalStyle = pos
    ? { top: `${pos.y}px`, left: `${pos.x}px` }
    : { top: "120rem", left: "730rem" };

  // -- Core --
  const [region, setRegion] = useState("North America");
  const [name, setName] = useState("");
  const [tone, setTone] = useState("grounded-realist");
  const [focus, setFocus] = useState({ citizens: true, civic: true });

  // -- Advanced --
  const [advancedOpen, setAdvancedOpen] = useState(false);
  const [playerRole, setPlayerRole] = useState<"chronicler" | "character">("chronicler");
  const [playerName, setPlayerName] = useState("");
  const [realWorldRefs, setRealWorldRefs] = useState<"fictional" | "real">("fictional");
  const [castDensity, setCastDensity] = useState("balanced");
  const [maturity, setMaturity] = useState("pg-13");
  const [secrets, setSecrets] = useState<"hidden" | "shown">("hidden");
  const [levelup, setLevelup] = useState(true);
  const [proactivity, setProactivity] = useState<"on-request" | "proactive">("on-request");
  const [git, setGit] = useState(false);
  // Peer-mod integrations. Default ON when detected — the player opts OUT,
  // not in (spec §7.1): installing the peer mod implies wanting it reflected
  // in the story. Unchecking omits the id from the written integrations[]
  // list, which the storyteller reads as a deliberate opt-out (see
  // template/CLAUDE.md "Peer-mod integration gate"). One state flag per wired
  // integration; only the detected ones render and reach integrations[].
  const [elections, setElections] = useState(true);
  const [infoloom, setInfoloom] = useState(true);
  const [customchirps, setCustomchirps] = useState(true);

  // The wired peer-mod integrations, rendered uniformly. Each shows as a real
  // default-on checkbox only when its detection binding is true; otherwise it's
  // simply absent (the snapshot wouldn't carry its data either). Adding the next
  // wired integration is one row here, not a new bespoke block.
  const WIRED_INTEGRATIONS = [
    { id: "elections", label: "Elections", available: electionsAvailable, checked: elections, set: setElections },
    { id: "infoloom", label: "InfoLoom", available: infoloomAvailable, checked: infoloom, set: setInfoloom },
    { id: "customchirps", label: "Custom Chirps", available: customChirpsAvailable, checked: customchirps, set: setCustomchirps },
  ];
  const anyWiredAvailable = WIRED_INTEGRATIONS.some((m) => m.available);

  // At least one focus lens must stay checked — a story can't focus on
  // nothing (spec §7.1). Unchecking the last one is a no-op.
  const toggleFocus = (key: "citizens" | "civic") => {
    setFocus((prev) => {
      const next = { ...prev, [key]: !prev[key] };
      if (!next.citizens && !next.civic) return prev;
      return next;
    });
  };

  const submit = () => {
    if (otherRunning) return;
    // Enabled integrations: only ids that are both detected and left checked.
    // An id detected-but-unchecked is a real opt-out (omitted here); an id not
    // detected can't be integrated, so it's never written.
    const integrations = WIRED_INTEGRATIONS
      .filter((m) => m.available && m.checked)
      .map((m) => m.id);
    const config = {
      region,
      name: name.trim(), // blank → C# treats as (suggest)
      tone,
      focus: [focus.citizens ? "citizens" : null, focus.civic ? "civic" : null].filter(Boolean),
      player_role: playerRole,
      player_character_name: playerRole === "character" ? playerName.trim() : "",
      real_world_refs: realWorldRefs,
      cast_density: castDensity,
      content_maturity: maturity,
      secrets_visibility: secrets,
      levelup_storylines: levelup,
      storyteller_proactivity: proactivity,
      git_versioning: git,
      integrations,
    };
    errorAtSubmit.current = lastError;
    foundCity(JSON.stringify(config));
    setSubmitted(true);
  };

  const later = () => {
    dismissQuickstart();
    onClose();
  };

  const startSession = () => {
    submitPrompt("/session-start");
    onClose();
  };

  const retry = () => {
    setSubmitted(false);
    setSawRun(false);
    setStalled(false);
  };

  const phase = wizardPhase({
    hasSummary: !!done,
    attempted,
    quickstartAvailable,
    foundingRunning,
    stalled,
    setupNeeded,
    cartoExporting,
  });
  const bodyRef = useRef<HTMLDivElement | null>(null);

  return (
    <div className={styles.wizModal} style={modalStyle} ref={modalRef}>
        <div className={styles.wizHeader} onMouseDown={onHeaderMouseDown}>
          <span className={styles.wizTitle}>Found your city</span>
          <button type="button" className={styles.wizClose} onClick={onClose}>×</button>
        </div>

        {phase === "provider" && (
          <div className={styles.wizGate}>
            <div className={styles.wizGateTitle}>Set up a language model first</div>
            <div className={styles.wizGateBody}>
              Open Options &gt; Ghostwriter, choose a provider, and paste an API key
              (or set up the Claude Code CLI). The founding step needs a model to
              write your city&rsquo;s story.
            </div>
          </div>
        )}

        {phase === "spatial" && (
          <div className={styles.wizGate}>
            <span className={styles.wizSpinner} />
            <div className={styles.wizGateTitle}>Mapping your terrain…</div>
            <div className={styles.wizGateBody}>
              Reading the map&rsquo;s elevation, water, and roads. This takes a
              moment and only happens once.
            </div>
          </div>
        )}

        {phase === "generating" && (
          <div className={styles.wizGate}>
            <span className={styles.wizSpinner} />
            <div className={styles.wizGateTitle}>
              Founding {name.trim() || "your city"}…
            </div>
            <div className={styles.wizGateBody}>
              Reading the spatial data, inferring the era, and writing the
              founding history. One moment.
            </div>
          </div>
        )}

        {phase === "result" && (
          <div className={styles.wizResult}>
            {done ? (
              <>
                <div className={styles.wizResultName}>{done.city_name}</div>
                <div className={styles.wizResultMeta}>
                  {done.region}{done.founded ? ` · founded ${done.founded}` : ""}
                </div>
                <div className={styles.wizResultPremise}>{done.premise}</div>
                <div className={styles.wizReminder} {...cohinline}>
                  Set your city&rsquo;s name in the game to <strong>{done.city_name}</strong> so
                  future exports land in the right folder. The save&rsquo;s name doesn&rsquo;t
                  count.
                </div>
              </>
            ) : (
              <>
                {/* No wizard_done summary (CLI provider, or the model skipped
                    the tool) — the founding still completed (bootstrapped). Show
                    a generic result; the full story is in the chat / canon. */}
                <div className={styles.wizResultName}>
                  {name.trim() || "Your city"} is founded
                </div>
                <div className={styles.wizResultPremise}>
                  The founding history and premise are written. See the chat for
                  the details.
                </div>
                <div className={styles.wizReminder}>
                  Give your city its name in the game so future exports land in the
                  right folder. The save&rsquo;s name doesn&rsquo;t count.
                </div>
              </>
            )}
            <div className={styles.wizFooter}>
              <button type="button" className={styles.wizFound} onClick={startSession}>
                Start session 1
              </button>
            </div>
          </div>
        )}

        {phase === "failed" && (
          <div className={styles.wizResult}>
            <div className={styles.wizResultName}>Founding didn&rsquo;t finish</div>
            <div className={styles.wizResultPremise}>
              {failureError
                ? `Something went wrong while founding the city: ${failureError}`
                : sawRun
                  ? "The run ended without founding the city. The chat may say why."
                  : "The founding run didn’t start."}
            </div>
            <div className={styles.wizFooter}>
              <button type="button" className={styles.wizLater} onClick={onClose}>
                Close
              </button>
              <button type="button" className={styles.wizFound} onClick={retry}>
                Back to form
              </button>
            </div>
          </div>
        )}

        {phase === "form" && (
          <>
            <div className={styles.wizBodyWrap}>
            <div className={styles.wizBody} ref={bodyRef}>
              {/* -- Core -- */}
              <div className={styles.wizField}>
                <label className={styles.wizLabel}>Region</label>
                <Dropdown value={region} options={REGIONS} onPick={setRegion} />
              </div>

              <div className={styles.wizField}>
                <label className={styles.wizLabel}>City name</label>
                <input
                  className={styles.wizInput}
                  value={name}
                  placeholder="Leave blank to let the storyteller suggest one"
                  onChange={(e) => setName(e.target.value)}
                />
              </div>

              <div className={styles.wizField}>
                <label className={styles.wizLabel}>Narrative tone</label>
                <PillRow value={tone} options={pills(TONES)} onPick={setTone} />
              </div>

              <div className={styles.wizField}>
                <label className={styles.wizLabel}>Narrative focus</label>
                <div className={styles.wizCheckRow}>
                  <button
                    type="button"
                    className={`${styles.wizCheck} ${focus.citizens ? styles.wizCheckOn : ""}`}
                    onClick={() => toggleFocus("citizens")}
                  >
                    <span className={styles.wizCheckBox}>{focus.citizens && <Check />}</span>
                    Citizens &amp; families
                  </button>
                  <button
                    type="button"
                    className={`${styles.wizCheck} ${focus.civic ? styles.wizCheckOn : ""}`}
                    onClick={() => toggleFocus("civic")}
                  >
                    <span className={styles.wizCheckBox}>{focus.civic && <Check />}</span>
                    Civic &amp; political
                  </button>
                </div>
                <div className={styles.wizHint}>
                  Both on tells the richest story; uncheck one to narrow it.
                </div>
              </div>

              {/* -- Advanced -- */}
              <button
                type="button"
                className={styles.wizAdvancedToggle}
                onClick={() => setAdvancedOpen((v) => !v)}
              >
                {/* Disclosure caret as inline SVG — Coherent/Gameface has no
                    emoji/symbol font, so the ▸/▾ geometric glyphs render as
                    tofu boxes. Hard-coded fill (matches the toggle color);
                    swap the path open/closed rather than CSS-rotate. */}
                <svg
                  width="8"
                  height="8"
                  viewBox="0 0 8 8"
                  style={{ marginRight: "6rem", verticalAlign: "middle" }}
                >
                  <path
                    d={advancedOpen ? "M0 2 L8 2 L4 7 Z" : "M2 0 L7 4 L2 8 Z"}
                    fill="rgba(91, 179, 230, 0.85)"
                  />
                </svg>
                Advanced / optional
              </button>

              {advancedOpen && (
                <div className={styles.wizAdvanced}>
                  <div className={styles.wizSectionLabel}>Story</div>

                  <div className={styles.wizField}>
                    <label className={styles.wizLabel}>Your place in the fiction</label>
                    <PillRow
                      value={playerRole}
                      options={[
                        { id: "chronicler", label: "Unseen chronicler" },
                        { id: "character", label: "Named character" },
                      ]}
                      onPick={(id) => setPlayerRole(id as "chronicler" | "character")}
                    />
                    {playerRole === "character" && (
                      <input
                        className={styles.wizInput}
                        value={playerName}
                        placeholder="Your character's name (blank = suggested)"
                        onChange={(e) => setPlayerName(e.target.value)}
                      />
                    )}
                  </div>

                  <div className={styles.wizField}>
                    <label className={styles.wizLabel}>Real-world references</label>
                    <PillRow
                      value={realWorldRefs}
                      options={[
                        { id: "fictional", label: "Fully fictional" },
                        { id: "real", label: "References real world" },
                      ]}
                      onPick={(id) => setRealWorldRefs(id as "fictional" | "real")}
                    />
                  </div>

                  <div className={styles.wizField}>
                    <label className={styles.wizLabel}>Cast density</label>
                    <PillRow value={castDensity} options={pills(CAST)} onPick={setCastDensity} />
                  </div>

                  <div className={styles.wizSectionLabel}>Settings &amp; behavior</div>

                  <div className={styles.wizField}>
                    <label className={styles.wizLabel}>Content maturity</label>
                    <PillRow value={maturity} options={pills(MATURITY)} onPick={setMaturity} />
                    <div className={styles.wizHint}>
                      Affects how explicitly detail is divulged to you — not what
                      story gets written.
                    </div>
                  </div>

                  <div className={styles.wizField}>
                    <label className={styles.wizLabel}>Secrets visibility</label>
                    <PillRow
                      value={secrets}
                      options={[
                        { id: "hidden", label: "Hidden" },
                        { id: "shown", label: "Shown" },
                      ]}
                      onPick={(id) => setSecrets(id as "hidden" | "shown")}
                    />
                  </div>

                  <div className={styles.wizField}>
                    <label className={styles.wizLabel}>Level-up storylines</label>
                    <PillRow
                      value={levelup ? "on" : "off"}
                      options={[
                        { id: "on", label: "On" },
                        { id: "off", label: "Off" },
                      ]}
                      onPick={(id) => setLevelup(id === "on")}
                    />
                  </div>

                  <div className={styles.wizField}>
                    <label className={styles.wizLabel}>Storyteller proactivity</label>
                    <PillRow
                      value={proactivity}
                      options={[
                        { id: "on-request", label: "On-request only" },
                        { id: "proactive", label: "Proactive" },
                      ]}
                      onPick={(id) => setProactivity(id as "on-request" | "proactive")}
                    />
                  </div>

                  <div className={styles.wizField}>
                    <label className={styles.wizLabel}>Git versioning</label>
                    <PillRow
                      value={git ? "on" : "off"}
                      options={[
                        { id: "off", label: "Off" },
                        { id: "on", label: "On" },
                      ]}
                      onPick={(id) => setGit(id === "on")}
                    />
                  </div>

                  <div className={styles.wizSectionLabel}>Mod integrations</div>
                  <div className={styles.wizField}>
                    <div className={styles.wizHint}>
                      {anyWiredAvailable
                        ? "Detected peer mods are on by default — uncheck to keep one out of the story."
                        : "None available yet — these light up once detected and supported."}
                    </div>
                    <div className={styles.wizCheckRow}>
                      {WIRED_INTEGRATIONS.filter((m) => m.available).map((m) => (
                        <button
                          key={m.id}
                          type="button"
                          className={`${styles.wizCheck} ${m.checked ? styles.wizCheckOn : ""}`}
                          onClick={() => m.set((v) => !v)}
                        >
                          <span className={styles.wizCheckBox}>{m.checked && <Check />}</span>
                          {m.label}
                        </button>
                      ))}
                      {PLANNED_INTEGRATIONS.map((m) => (
                        <button
                          key={m.id}
                          type="button"
                          className={`${styles.wizCheck} ${styles.wizCheckDisabled}`}
                          disabled
                        >
                          <span className={styles.wizCheckBox} />
                          {m.label} <span className={styles.wizPlanned}>{m.issue}</span>
                        </button>
                      ))}
                    </div>
                  </div>
                </div>
              )}
            </div>
            <ScrollIndicator scrollRef={bodyRef} />
            </div>

            {otherRunning && (
              <div className={styles.wizBusy}>
                Another run is in progress. You can found the city when it finishes.
              </div>
            )}
            <div className={styles.wizFooter}>
              <button type="button" className={styles.wizLater} onClick={later}>
                Later
              </button>
              <button
                type="button"
                className={styles.wizFound}
                disabled={otherRunning}
                onClick={submit}
              >
                Found my city
              </button>
            </div>
          </>
        )}
    </div>
  );
}

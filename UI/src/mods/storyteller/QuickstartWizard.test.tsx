import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { render, screen, fireEvent, act } from "@testing-library/react";
import { bindValue, trigger } from "cs2/api";
import { QuickstartWizard, RUN_ENDED_GRACE_MS, RUN_START_TIMEOUT_MS } from "./QuickstartWizard";
// Creates the bindings the component reads before the tests set them.
import "./bindings";

// No automatic run: each test plays the C# side itself.
vi.mock("cs2/api", async (importOriginal) => ({
  ...(await importOriginal<object>()),
  trigger: vi.fn(),
}));

const set = (name: string, value: unknown) =>
  act(() => { bindValue("CityStoryMod", name, value); });
const advance = (ms: number) => act(() => { vi.advanceTimersByTime(ms); });
const click = (name: string) => fireEvent.click(screen.getByRole("button", { name }));
const nameBox = () => screen.getByPlaceholderText(/Leave blank/) as HTMLInputElement;

function fillAndSubmit() {
  render(<QuickstartWizard onClose={() => {}} />);
  fireEvent.change(nameBox(), { target: { value: "Testville" } });
  click("Found my city");
}

describe("QuickstartWizard", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.mocked(trigger).mockClear();
    set("isRunning", false);
    set("runName", "");
    set("lastError", "");
    set("wizardDone", "");
    set("quickstartAvailable", true);
    set("setupNeeded", false);
    set("cartoExporting", false);
  });
  afterEach(() => { vi.useRealTimers(); });

  it("offers a retry with the entries kept when the run ends without founding", () => {
    fillAndSubmit();
    set("runName", "quickstart-found");
    set("isRunning", true);
    expect(screen.getByText("Founding Testville…")).toBeInTheDocument();
    set("isRunning", false);
    set("runName", "");
    advance(RUN_ENDED_GRACE_MS);
    expect(screen.getByText(/ended without founding/)).toBeInTheDocument();
    click("Back to form");
    expect(nameBox().value).toBe("Testville");
  });

  it("shows the run's error", () => {
    fillAndSubmit();
    set("runName", "quickstart-found");
    set("runName", "");
    set("lastError", "Out of credit");
    advance(RUN_ENDED_GRACE_MS);
    expect(screen.getByText(/Out of credit/)).toBeInTheDocument();
  });

  it("says so when the run is refused and never starts", () => {
    set("lastError", "an older failure");
    fillAndSubmit();
    advance(RUN_START_TIMEOUT_MS - 1);
    expect(screen.getByText("Founding Testville…")).toBeInTheDocument();
    advance(1);
    expect(screen.getByText("The founding run didn’t start.")).toBeInTheDocument();
    expect(screen.queryByText(/older failure/)).toBeNull();
    click("Back to form");
    expect(nameBox().value).toBe("Testville");
  });

  it("shows the result when the city stops being fresh", () => {
    fillAndSubmit();
    set("runName", "quickstart-found");
    set("quickstartAvailable", false);
    set("runName", "");
    advance(RUN_START_TIMEOUT_MS);
    expect(screen.getByText("Testville is founded")).toBeInTheDocument();
  });

  it("holds founding back while another run is in flight", () => {
    set("runName", "ui-prompt");
    set("isRunning", true);
    render(<QuickstartWizard onClose={() => {}} />);
    expect(screen.getByText(/Another run is in progress/)).toBeInTheDocument();
    expect(screen.queryByText(/^Founding /)).toBeNull();
    expect(screen.getByRole("button", { name: "Found my city" })).toBeDisabled();
    click("Found my city");
    expect(trigger).not.toHaveBeenCalled();
  });
});

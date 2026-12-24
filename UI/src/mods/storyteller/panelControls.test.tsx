import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { render, screen, fireEvent, act } from "@testing-library/react";
import { bindValue, trigger } from "cs2/api";
import { StorytellerToolbar } from "./StorytellerToolbar";
import { CLEAR_ARM_DELAY_MS } from "./ClearChatButton";

vi.mock("cs2/api", async (importOriginal) => ({
  ...(await importOriginal<object>()),
  trigger: vi.fn(),
}));

const set = (name: string, value: unknown) =>
  act(() => { bindValue("CityStoryMod", name, value); });
const advance = (ms: number) => act(() => { vi.advanceTimersByTime(ms); });
const click = (name: string) => fireEvent.click(screen.getByRole("button", { name }));
const ONE_MESSAGE = JSON.stringify([{ role: "user", text: "hello" }]);

beforeEach(() => {
  vi.useFakeTimers();
  vi.mocked(trigger).mockClear();
  set("messages", ONE_MESSAGE);
  set("isRunning", false);
  set("lastError", "");
  set("lastNotice", "");
  set("canonTree", "{}");
  set("quickstartAvailable", false);
  set("cartoAvailable", true);
  set("cartoExporting", false);
  set("cartoResult", "ok:1");
});
afterEach(() => { vi.useRealTimers(); });

const openPanel = () => {
  render(<StorytellerToolbar />);
  click("Ghostwriter");
};

describe("Refresh map outcome", () => {
  it("claims nothing while the result is unchanged", () => {
    openPanel();
    click("Refresh map");
    advance(10000);
    expect(screen.queryByText("Map data updated")).toBeNull();
    expect(screen.getByRole("button", { name: "Refresh map" })).toBeEnabled();
  });

  it("reports success once the result changes and the hold has passed", () => {
    openPanel();
    click("Refresh map");
    set("cartoResult", "ok:2");
    expect(screen.queryByText("Map data updated")).toBeNull();
    advance(1500);
    expect(screen.getByText("Map data updated")).toBeInTheDocument();
    advance(4000);
    expect(screen.queryByText("Map data updated")).toBeNull();
  });

  it("reports a failed export", () => {
    openPanel();
    click("Refresh map");
    set("cartoResult", "failed:2");
    advance(1500);
    expect(screen.getByText(/Map update failed/)).toBeInTheDocument();
    expect(screen.queryByText("Map data updated")).toBeNull();
  });
});

describe("Clear chat", () => {
  const cleared = () =>
    vi.mocked(trigger).mock.calls.filter((c) => c[1] === "clearMessages").length;

  it("needs a second press, and a double-click isn't one", () => {
    openPanel();
    click("Clear chat");
    click("Click again to clear");
    expect(cleared()).toBe(0);
    advance(CLEAR_ARM_DELAY_MS);
    click("Click again to clear");
    expect(cleared()).toBe(1);
  });

  it("disarms after a while", () => {
    openPanel();
    click("Clear chat");
    advance(4000);
    expect(screen.getByRole("button", { name: "Clear chat" })).toBeInTheDocument();
    expect(cleared()).toBe(0);
  });

  it("is disabled during a run and for an empty chat", () => {
    openPanel();
    set("isRunning", true);
    expect(screen.getByRole("button", { name: "Clear chat" })).toBeDisabled();
    set("isRunning", false);
    set("messages", "[]");
    expect(screen.getByRole("button", { name: "Clear chat" })).toBeDisabled();
  });
});

describe("notice", () => {
  it("shows lastNotice as a note", () => {
    openPanel();
    set("lastNotice", "Reached the step limit.");
    expect(screen.getByText("Reached the step limit.")).toBeInTheDocument();
    expect(screen.getByText("note")).toBeInTheDocument();
  });
});

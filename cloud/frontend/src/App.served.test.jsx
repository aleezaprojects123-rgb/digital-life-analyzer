// =====================================================================================================================
// TEST DATA. Everything below that looks like a report is MADE UP for these tests (tiny numbers). It is not real activity.
// These tests show the whole page when it is served by the agent: index.html carries <meta name="dla-ui-token">, and the page asks
// the agent's own routes on its own address with that value in X-DLA-UI-Token. The token below is made up and belongs to nothing.
// =====================================================================================================================
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import App from "./App.jsx";

const TOKEN = "S3rvedS3rvedS3rvedS3rvedS3rvedS3rvedS3rv";
const ROUTES = ["/dashboard/today", "/reports/weekly/current", "/reports/weekly/previous", "/reports/monthly/current", "/reports/monthly/previous"];

const today = () => ({
  date: "2026-10-31",
  totalSeconds: 600,
  platforms: [{ platform: "instagram", totalSeconds: 300, content: { reels: 3 } }],
  otherPlatformsSeconds: 300,
});
const report = (kind) => ({
  kind,
  firstDay: kind === "Weekly" ? "2026-10-26" : "2026-10-01",
  lastDay: kind === "Weekly" ? "2026-11-01" : "2026-10-31",
  timeZoneId: "Test/Zone",
  totalSeconds: 600,
  platforms: [{ platform: "instagram", seconds: 300 }],
  otherPlatformsSeconds: 300,
  content: [{ platform: "instagram", activityType: "reel", count: 3, watchSeconds: 100 }],
  days: [{ date: "2026-10-26", dayOfWeek: "Monday", totalSeconds: 600 }],
  status: "InProgress",
  weeks: [],
});

function fakeAgent(answerFor) {
  const fn = vi.fn((url) => {
    const [status, body] = answerFor(url);
    return Promise.resolve({ ok: status >= 200 && status < 300, status, json: async () => body });
  });
  vi.stubGlobal("fetch", fn);
  return fn;
}
const healthy = (url) => [200, url === "/dashboard/today" ? today() : report(url.includes("weekly") ? "Weekly" : "Monthly")];

function addTokenTag(content = TOKEN) {
  const meta = document.createElement("meta");
  meta.setAttribute("name", "dla-ui-token");
  meta.setAttribute("content", content);
  document.head.append(meta);
}

beforeEach(() => {
  window.localStorage.clear();
  vi.useFakeTimers({ toFake: ["Date"] });
  vi.setSystemTime(new Date(2026, 9, 31, 12, 0, 0)); // Saturday 31 October 2026
});

afterEach(() => {
  cleanup();
  document.head.querySelectorAll('meta[name="dla-ui-token"]').forEach((m) => m.remove());
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const openTab = (name) => fireEvent.click(screen.getByRole("button", { name }));

describe("the page served by the agent", () => {
  it("shows today's numbers and asks the five routes on its own address, each with the token and nothing else added", async () => {
    addTokenTag();
    const fn = fakeAgent(healthy);
    render(<App />);
    expect(await screen.findByText("Saturday, 31 October")).toBeInTheDocument();
    openTab("Weekly");
    expect(await screen.findByRole("button", { name: /previous/i })).toBeInTheDocument();
    openTab("Monthly");
    await vi.waitFor(() => expect(new Set(fn.mock.calls.map((c) => c[0]))).toEqual(new Set(ROUTES)));

    for (const [url, options] of fn.mock.calls) {
      expect(ROUTES).toContain(url);
      expect(url).not.toMatch(/^\/agent|:\/\/|^\/\//);
      expect(options.headers).toEqual({ Accept: "application/json", "X-DLA-UI-Token": TOKEN });
    }
  });

  it("a 403 still shows the 'not sharing reports' message, and the token appears nowhere on the screen", async () => {
    addTokenTag();
    fakeAgent(() => [403, null]);
    const { container } = render(<App />);
    expect(await screen.findByRole("heading", { name: "Can't reach the Digital Life Analyzer app on this PC" })).toBeInTheDocument();
    expect(screen.getByRole("alert")).toHaveTextContent("not sharing reports right now");
    expect(container.innerHTML).not.toContain(TOKEN);
    expect(document.body.textContent).not.toContain(TOKEN);
  });

  it.each([
    ["an error from the agent (500)", () => [500, { error: "report_failed" }], "reported a problem"],
    ["something that is not a report", () => [200, { hello: "world" }], "could not read"],
    ["the agent not answering (502)", () => [502, {}], "tray icon"],
  ])("%s: the message is shown and does not hold the token", async (_name, answer, words) => {
    addTokenTag();
    fakeAgent(answer);
    render(<App />);
    await screen.findByRole("alert");
    expect(screen.getByRole("alert")).toHaveTextContent(words);
    expect(document.body.innerHTML).not.toContain(TOKEN);
  });

  it("'Try again' asks again with the token", async () => {
    addTokenTag();
    let answer = [403, null];
    const fn = fakeAgent(() => answer);
    render(<App />);
    await screen.findByRole("alert");
    answer = [200, today()];
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByText("Saturday, 31 October")).toBeInTheDocument();
    expect(fn.mock.calls).toHaveLength(2);
    expect(fn.mock.calls.every(([, o]) => o.headers["X-DLA-UI-Token"] === TOKEN)).toBe(true);
  });

  it("the token is not shown, logged or stored while the screens are used", async () => {
    const spies = ["log", "info", "warn", "error", "debug"].map((m) => vi.spyOn(console, m).mockImplementation(() => {}));
    addTokenTag();
    fakeAgent(healthy);
    const { container } = render(<App />);
    await screen.findByText("Saturday, 31 October");
    openTab("Weekly");
    await screen.findByRole("button", { name: /previous/i });
    openTab("Monthly");
    await vi.waitFor(() => expect(container.querySelector("main")).not.toBeNull());

    expect(container.innerHTML).not.toContain(TOKEN);
    expect(JSON.stringify({ ...window.localStorage })).not.toContain(TOKEN);
    expect(spies.flatMap((s) => s.mock.calls).flat().map(String).join("\n")).not.toContain(TOKEN);
  });
});

describe("development (no tag): as before", () => {
  it("asks /agent/... with no token header", async () => {
    const fn = fakeAgent((url) => healthy(url.replace(/^\/agent/, "")));
    render(<App />);
    expect(await screen.findByText("Saturday, 31 October")).toBeInTheDocument();
    for (const [url, options] of fn.mock.calls) {
      expect(url).toBe("/agent/dashboard/today");
      expect(Object.keys(options.headers)).toEqual(["Accept"]);
    }
  });

  it("an empty tag counts as no tag", async () => {
    addTokenTag("");
    const fn = fakeAgent((url) => healthy(url.replace(/^\/agent/, "")));
    render(<App />);
    expect(await screen.findByText("Saturday, 31 October")).toBeInTheDocument();
    expect(fn.mock.calls[0][0]).toBe("/agent/dashboard/today");
    expect(fn.mock.calls[0][1].headers).toEqual({ Accept: "application/json" });
  });
});

// =====================================================================================================================
// TEST DATA. Everything below is made-up test data verifying Activity Periods parsing and UI separation from website totals.
// =====================================================================================================================
import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import App from "./App.jsx";
import { parseReport, parseToday } from "./dataSource.js";

function fakeAgent(routes) {
  const fn = vi.fn((url) => {
    const answer = routes[url];
    if (!answer) return Promise.resolve({ ok: false, status: 404, json: async () => null });
    return Promise.resolve({ ok: true, status: 200, json: async () => answer });
  });
  vi.stubGlobal("fetch", fn);
  return fn;
}

const sampleActivity = () => ({
  totalSeconds: 900,
  periodCount: 2,
  excludedCount: 1,
  excludedSeconds: 180,
  categories: [
    { category: "Work & Productivity", seconds: 720, periodCount: 1 },
    { category: "Other / Unknown", seconds: 180, periodCount: 1 },
  ],
  periods: [
    {
      id: "act-11111111-1111-1111-1111-111111111111",
      start: "2026-10-31T09:00:00Z",
      end: "2026-10-31T09:12:00Z",
      durationSeconds: 720,
      category: "Work & Productivity",
      evidenceState: "strong",
      status: "classified",
      method: "rules",
      appProcess: "code",
      hasMedia: false,
    },
    {
      id: "act-22222222-2222-2222-2222-222222222222",
      start: "2026-10-31T09:12:00Z",
      end: "2026-10-31T09:15:00Z",
      durationSeconds: 180,
      category: "Work & Productivity", // Deliberately leaked in raw payload to test Policy A defensive scrubbing
      evidenceState: "strong",
      status: "excluded",
      method: "rules",
      appProcess: "1password",
      hasMedia: true,
    },
  ],
});

const emptyWebsiteToday = (over = {}) => ({
  date: "2026-10-31",
  totalSeconds: 0,
  platforms: [
    { platform: "instagram", totalSeconds: 0, content: { reels: 0 } },
    { platform: "youtube", totalSeconds: 0, content: { shorts: 0, videos: 0 } },
    { platform: "tiktok", totalSeconds: 0, content: { videos: 0 } },
    { platform: "facebook", totalSeconds: 0, content: { reels: 0 } },
  ],
  otherPlatformsSeconds: 0,
  ...over,
});

const weeklyWithActivity = () => ({
  kind: "Weekly",
  firstDay: "2026-10-26",
  lastDay: "2026-11-01",
  timeZoneId: "Test/Zone",
  totalSeconds: 600,
  platforms: [{ platform: "youtube", seconds: 600 }],
  otherPlatformsSeconds: 0,
  content: [{ platform: "youtube", activityType: "video", count: 1, watchSeconds: 600 }],
  days: [{ date: "2026-10-26", dayOfWeek: "Monday", totalSeconds: 600 }],
  status: "InProgress",
  weeks: [],
  activity: sampleActivity(),
});

beforeEach(() => {
  window.localStorage.clear();
  vi.useFakeTimers({ toFake: ["Date"] });
  vi.setSystemTime(new Date(2026, 9, 31, 12, 0, 0));
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe("Activity periods parsing and UI", () => {
  it("parseToday and parseReport preserve activity periods and defensively scrub excluded records", () => {
    const today = parseToday(emptyWebsiteToday({ activity: sampleActivity() }));
    expect(today.totalSeconds).toBe(0);
    expect(today.activity.totalSeconds).toBe(900);
    expect(today.activity.periodCount).toBe(2);

    const excluded = today.activity.periods[1];
    expect(excluded.status).toBe("excluded");
    expect(excluded.category).toBe("Other / Unknown");
    expect(excluded.evidenceState).toBe("missing");
    expect(excluded.appProcess).toBeNull();
    expect(excluded.hasMedia).toBe(false);

    const rep = parseReport(weeklyWithActivity());
    expect(rep.totalSeconds).toBe(600);
    expect(rep.activity.totalSeconds).toBe(900);
  });

  it("shows Activity periods on Today even when website totalSeconds is 0, keeping totals separate", async () => {
    fakeAgent({
      "/agent/dashboard/today": emptyWebsiteToday({ activity: sampleActivity() }),
    });
    render(<App />);

    const heading = await screen.findByRole("heading", { name: "Activity periods", level: 2 });
    const section = heading.closest("section");
    expect(section).not.toBeNull();
    const categoriesList = section.querySelector(".activity-categories");
    expect(categoriesList).not.toBeNull();
    expect(within(categoriesList).getByText("Work & Productivity")).toBeInTheDocument();
    expect(within(categoriesList).getByText("Other / Unknown")).toBeInTheDocument();
    expect(within(section).getByText(/1 excluded period/)).toBeInTheDocument();

    // Website total remains 0h 00m (not combined with 15m activity time)
    const totalCard = document.querySelector(".total-card");
    expect(totalCard?.textContent).toContain("0h 00m");

    // Recent periods start collapsed and expand on click
    const toggle = within(section).getByRole("button", { name: /Recent activity periods/ });
    expect(toggle).toHaveAttribute("aria-expanded", "false");
    fireEvent.click(toggle);
    expect(toggle).toHaveAttribute("aria-expanded", "true");
    expect(within(section).getByText(/code · classified · strong/)).toBeVisible();
    expect(within(section).getByText(/Excluded app · excluded · missing/)).toBeVisible();
    expect(within(section).queryByText(/1password/)).toBeNull();
  });

  it("renders Activity periods on Weekly report separately from website cards", async () => {
    fakeAgent({
      "/agent/dashboard/today": emptyWebsiteToday({ activity: sampleActivity() }),
      "/agent/reports/weekly/current": weeklyWithActivity(),
      "/agent/reports/weekly/previous": weeklyWithActivity(),
    });
    render(<App />);
    await screen.findByRole("heading", { name: "Activity periods", level: 2 });
    fireEvent.click(screen.getByRole("button", { name: "Weekly" }));

    const heading = await screen.findByRole("heading", { name: "Activity periods", level: 2 });
    expect(heading).toBeInTheDocument();
    expect(document.querySelector(".report-total .total-time")?.textContent).toBe("0h 10m");
  });

  it("shows an empty message, not an error, when the agent sends no activity data", async () => {
    fakeAgent({
      "/agent/dashboard/today": emptyWebsiteToday({
        totalSeconds: 600,
        platforms: [{ platform: "youtube", totalSeconds: 600, content: { shorts: 0, videos: 1 } }],
      }),
    });
    render(<App />);

    const heading = await screen.findByRole("heading", { name: "Activity periods", level: 2 });
    const section = heading.closest("section");
    expect(within(section).getByText("No desktop activity has been recorded for this period.")).toBeVisible();
    expect(within(section).queryByRole("button")).toBeNull();
    expect(screen.queryByRole("alert")).toBeNull();
  });
});

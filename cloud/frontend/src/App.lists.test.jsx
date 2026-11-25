// =====================================================================================================================
// TEST DATA. Everything below that looks like a report, a title or a site is MADE UP for these tests (tiny numbers, invented titles
// and example.org domains). It is not real activity and it is not used by the app.
// The whole page with the agent's two new lists (links and sites) on Today, Weekly and Monthly, and without them (an older agent).
// =====================================================================================================================
import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import App from "./App.jsx";

const remainder = (items = 0, seconds = 0, visits = 0) => ({ items, seconds, visits });
const links = () => [
  { platform: "instagram", items: [{ title: "Funny Cat", activityType: "reel", seconds: 90, visits: 2 }], untitled: { seconds: 30, visits: 1 }, notListed: remainder() },
  { platform: "youtube", items: [{ title: "Slow Cooking", activityType: "video", seconds: 600, visits: 1 }], untitled: { seconds: 0, visits: 0 }, notListed: remainder(2, 50, 3) },
  { platform: "tiktok", items: [], untitled: { seconds: 0, visits: 0 }, notListed: remainder() },
  { platform: "facebook", items: [], untitled: { seconds: 120, visits: 4 }, notListed: remainder() },
];
const sites = () => ({
  sites: [{ domain: "docs.example.org", seconds: 900, quickVisit: false }, { domain: "quick.example.org", seconds: 120, quickVisit: true }],
  notListed: { sites: 0, seconds: 0 },
  quickVisitSites: 1,
  quickVisitSeconds: 120,
});

const today = (over = {}) => ({
  date: "2026-10-31",
  totalSeconds: 3600,
  platforms: [
    { platform: "instagram", totalSeconds: 600, content: { reels: 3 } },
    { platform: "youtube", totalSeconds: 800, content: { shorts: 0, videos: 1 } },
    { platform: "tiktok", totalSeconds: 500, content: { videos: 0 } },
    { platform: "facebook", totalSeconds: 400, content: { reels: 0 } },
  ],
  otherPlatformsSeconds: 300,
  ...over,
});
const report = (kind, over = {}) => ({
  kind,
  firstDay: kind === "Weekly" ? "2026-10-26" : "2026-10-01",
  lastDay: kind === "Weekly" ? "2026-11-01" : "2026-10-31",
  timeZoneId: "Test/Zone",
  totalSeconds: 3600,
  platforms: [{ platform: "instagram", seconds: 600 }, { platform: "youtube", seconds: 800 }, { platform: "tiktok", seconds: 500 }, { platform: "facebook", seconds: 400 }],
  otherPlatformsSeconds: 300,
  content: [{ platform: "instagram", activityType: "reel", count: 3, watchSeconds: 100 }],
  days: [{ date: "2026-10-26", dayOfWeek: "Monday", totalSeconds: 3600 }],
  status: "InProgress",
  weeks: kind === "Monthly" ? [{ number: 1, firstDay: "2026-10-01", lastDay: "2026-10-07", totalSeconds: 3600 }] : [],
  ...over,
});

function fakeAgent({ withLists = true, linkList = links(), siteList = sites() } = {}) {
  const extra = withLists ? { links: linkList, sites: siteList } : {};
  const fn = vi.fn((url) => {
    const body = url.endsWith("/dashboard/today") ? today(extra) : report(url.includes("weekly") ? "Weekly" : "Monthly", extra);
    return Promise.resolve({ ok: true, status: 200, json: async () => body });
  });
  vi.stubGlobal("fetch", fn);
  return fn;
}

beforeEach(() => {
  window.localStorage.clear();
  vi.useFakeTimers({ toFake: ["Date"] });
  vi.setSystemTime(new Date(2026, 9, 31, 12, 0, 0)); // Saturday 31 October 2026
});
afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const openTab = (name) => fireEvent.click(screen.getByRole("button", { name }));
const toggles = () => screen.getAllByRole("button", { name: /Top videos \/ links/ });
const cardOf = (container, key) => container.querySelector(`[data-platform="${key}"]`);

/** The screens in the order the user can reach them, each with how to wait until it is on the screen. */
const SCREENS = [
  ["Today", null, () => screen.findByText("Saturday, 31 October")],
  ["Weekly", "Weekly", () => screen.findByRole("heading", { name: "Weekly report" })],
  ["Monthly", "Monthly", () => screen.findByRole("heading", { name: "Monthly report" })],
];

describe.each(SCREENS)("%s screen, with the new lists", (name, tab, ready) => {
  async function show(agentOpts) {
    fakeAgent(agentOpts);
    const view = render(<App />);
    await screen.findByText("Saturday, 31 October");
    if (tab) openTab(name);
    await ready();
    await screen.findByRole("heading", { name: "Sites", level: 2 });
    return view;
  }

  it("has a collapsed 'Top videos / links' button on each of the four platform cards, and no 'Other sites' card", async () => {
    const { container } = await show();
    expect(toggles()).toHaveLength(4);
    for (const key of ["instagram", "youtube", "tiktok", "facebook"]) {
      const inCard = within(cardOf(container, key)).getByRole("button", { name: /Top videos \/ links/ });
      expect(inCard).toHaveAttribute("aria-expanded", "false");
    }
    expect(cardOf(container, "other")).toBeNull();
    expect(screen.getByText("Funny Cat")).not.toBeVisible();
  });

  it("opens a card to show its titles, the untitled bucket and 'and N more', without asking the agent again", async () => {
    const fn = fakeAgent();
    const { container } = render(<App />);
    await screen.findByText("Saturday, 31 October");
    if (tab) openTab(name);
    await ready();
    const calls = fn.mock.calls.length;

    fireEvent.click(within(cardOf(container, "youtube")).getByRole("button", { name: /Top videos/ }));
    fireEvent.click(within(cardOf(container, "instagram")).getByRole("button", { name: /Top videos/ }));

    expect(screen.getByText("Slow Cooking")).toBeVisible();
    expect(cardOf(container, "youtube").textContent).toContain("and 2 more · 1m");
    expect(screen.getByText("Funny Cat")).toBeVisible();
    expect(cardOf(container, "instagram").textContent).toContain("Untitled (1 item) · 1m");
    expect(fn.mock.calls.length).toBe(calls); // opening a card reads nothing more
  });

  it("says 'No titles recorded yet' for TikTok and that Facebook records no titles", async () => {
    const { container } = await show();
    fireEvent.click(within(cardOf(container, "tiktok")).getByRole("button", { name: /Top videos/ }));
    fireEvent.click(within(cardOf(container, "facebook")).getByRole("button", { name: /Top videos/ }));
    expect(within(cardOf(container, "tiktok")).getByText("No titles recorded yet")).toBeVisible();
    expect(within(cardOf(container, "facebook")).getByText("Titles aren't recorded for Facebook")).toBeVisible();
  });

  it("has the Sites section below the platform cards with Quick visits only (no duplicate main sites) and the privacy line", async () => {
    const { container } = await show();
    const sitesSection = screen.getByRole("heading", { name: "Sites", level: 2 }).closest("section");
    const cards = container.querySelectorAll(".platform-card");
    const lastCard = cards[cards.length - 1];
    // 'below': the section comes after the last platform card in the page
    expect(lastCard.compareDocumentPosition(sitesSection) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();

    // Main website (>= 300s) is in a main card, NOT duplicated in SitesSection
    expect(cardOf(container, "docs.example.org")).toBeTruthy();
    expect(within(sitesSection).queryByText("docs.example.org")).toBeNull();
    expect(within(sitesSection).queryByRole("heading", { name: /Main sites/ })).toBeNull();

    // Quick visit (< 300s) is in Quick visits, NOT in a main card
    expect(cardOf(container, "quick.example.org")).toBeNull();
    expect(within(sitesSection).getByText("quick.example.org")).toBeInTheDocument();
    expect(within(sitesSection).getByText("1 site · 2m in total")).toBeInTheDocument();
    expect(within(sitesSection).getByText("Titles and sites stay on this PC")).toBeInTheDocument();
  });

  it("places a 300s website in a main card only and a 299s website in Quick visits only", async () => {
    const boundarySites = {
      sites: [
        { domain: "exact300.example.org", seconds: 300, quickVisit: false },
        { domain: "under299.example.org", seconds: 299, quickVisit: true },
      ],
      notListed: { sites: 0, seconds: 0 },
      quickVisitSites: 1,
      quickVisitSeconds: 299,
    };
    const { container } = await show({ siteList: boundarySites });
    const sitesSection = screen.getByRole("heading", { name: "Sites", level: 2 }).closest("section");

    expect(cardOf(container, "exact300.example.org")).toBeTruthy();
    expect(within(sitesSection).queryByText("exact300.example.org")).toBeNull();

    expect(cardOf(container, "under299.example.org")).toBeNull();
    expect(within(sitesSection).getByText("under299.example.org")).toBeInTheDocument();
  });
});

describe("an older agent (no links, no sites)", () => {
  it.each(SCREENS)("%s screen: as before, with no titles buttons and no Sites section", async (name, tab, ready) => {
    fakeAgent({ withLists: false });
    const { container } = render(<App />);
    await screen.findByText("Saturday, 31 October");
    if (tab) openTab(name);
    await ready();

    expect(screen.queryByRole("button", { name: /Top videos/ })).toBeNull();
    expect(screen.queryByRole("heading", { name: "Sites" })).toBeNull();
    expect(screen.queryByText("Titles and sites stay on this PC")).toBeNull();
    expect(container.querySelectorAll(".platform-card")).toHaveLength(4);
  });
});

describe("empty lists from a current agent", () => {
  const emptyLinks = () => ["instagram", "youtube", "tiktok", "facebook"].map((platform) => ({ platform, items: [], untitled: { seconds: 0, visits: 0 }, notListed: remainder() }));
  const noSites = () => ({ sites: [], notListed: { sites: 0, seconds: 0 }, quickVisitSites: 0, quickVisitSeconds: 0 });

  it.each(SCREENS)("%s screen: 'No titles recorded yet' on every platform and 'No other sites tracked in this period'", async (name, tab, ready) => {
    fakeAgent({ linkList: emptyLinks(), siteList: noSites() });
    const { container } = render(<App />);
    await screen.findByText("Saturday, 31 October");
    if (tab) openTab(name);
    await ready();
    await screen.findByText("No other sites tracked in this period");

    expect(toggles()).toHaveLength(4); // the cards always stay, with or without titles
    for (const key of ["youtube", "tiktok"]) {
      fireEvent.click(within(cardOf(container, key)).getByRole("button", { name: /Top videos/ }));
      expect(within(cardOf(container, key)).getByText("No titles recorded yet")).toBeVisible();
    }
    fireEvent.click(within(cardOf(container, "instagram")).getByRole("button", { name: /Top videos/ }));
    expect(within(cardOf(container, "instagram")).getByText("Titles aren't recorded for Instagram Reels")).toBeVisible();
  });
});

describe("untrusted text on the whole page", () => {
  it("a title and a site with markup in them are shown as text and nothing is created from them", async () => {
    const alert = vi.fn();
    vi.stubGlobal("alert", alert);
    const evilLinks = links();
    evilLinks[1].items = [
      { title: "<script>alert(1)</script>", activityType: "video", seconds: 60, visits: 1 },
      { title: "<img src=x onerror=alert(2)>", activityType: "video", seconds: 50, visits: 1 },
    ];
    const evilSites = sites();
    evilSites.sites = [{ domain: "<img src=x onerror=alert(3)>.example.org", seconds: 900, quickVisit: false }];
    fakeAgent({ linkList: evilLinks, siteList: evilSites });
    const { container } = render(<App />);
    await screen.findByText("Saturday, 31 October");
    await screen.findByRole("heading", { name: "Sites", level: 2 });
    fireEvent.click(within(cardOf(container, "youtube")).getByRole("button", { name: /Top videos/ }));

    expect(screen.getByText("<script>alert(1)</script>")).toBeVisible();
    expect(screen.getByText("<img src=x onerror=alert(2)>")).toBeVisible();
    expect(screen.getAllByText("<img src=x onerror=alert(3)>.example.org").length).toBeGreaterThanOrEqual(1);
    expect(container.querySelector("script, [onerror]")).toBeNull();
    expect(container.querySelector(".titles-body img, .sites-card img, .titles-body a, .sites-card a")).toBeNull();
    expect(alert).not.toHaveBeenCalled();
  });

  it("the page still fetches only the agent's routes while the lists are used", async () => {
    const fn = fakeAgent();
    const { container } = render(<App />);
    await screen.findByText("Saturday, 31 October");
    fireEvent.click(within(cardOf(container, "youtube")).getByRole("button", { name: /Top videos/ }));
    openTab("Weekly");
    await screen.findByRole("heading", { name: "Weekly report" });
    const urls = new Set(fn.mock.calls.map((c) => c[0]));
    expect([...urls].every((u) => /^\/agent\/(dashboard\/today|reports\/(weekly|monthly)\/(current|previous))$/.test(u))).toBe(true);
  });
});

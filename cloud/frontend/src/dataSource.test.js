// TEST DATA below is made up for these tests. It is not real activity and it is not used by the app.
import { afterEach, describe, expect, it, vi } from "vitest";
import { AgentError, fetchReport, fetchToday, parseItemUrl, parseReport, parseToday } from "./dataSource.js";

// TEST DATA: what the agent sends (field names as in Reports/DashboardModels.cs and ReportModels.cs, camelCase).
const rawToday = () => ({
  date: "2026-10-31",
  totalSeconds: 600.5,
  platforms: [
    { platform: "instagram", totalSeconds: 300, content: { reels: 3 } },
    { platform: "youtube", totalSeconds: 200, content: { shorts: 1, videos: 2 } },
  ],
  otherPlatformsSeconds: 100.5,
});

const rawReport = () => ({
  kind: "Weekly",
  firstDay: "2026-10-26",
  lastDay: "2026-11-01",
  timeZoneId: "Test/Zone",
  totalSeconds: 100,
  platforms: [{ platform: "instagram", seconds: 60 }],
  otherPlatformsSeconds: 40,
  content: [{ platform: "instagram", activityType: "reel", count: 2, watchSeconds: 30 }],
  days: [{ date: "2026-10-26", dayOfWeek: "Monday", totalSeconds: 100 }],
  status: "InProgress",
  weeks: [],
});

function stubFetch(answer) {
  const fn = vi.fn(async () => {
    if (answer instanceof Error) throw answer;
    return { ok: answer.status >= 200 && answer.status < 300, status: answer.status, json: async () => { if (answer.notJson) throw new SyntaxError("not json"); return answer.body; } };
  });
  vi.stubGlobal("fetch", fn);
  return fn;
}

afterEach(() => vi.unstubAllGlobals());

describe("which routes are read", () => {
  it("reads today from /agent/dashboard/today, without a cache", async () => {
    const fn = stubFetch({ status: 200, body: rawToday() });
    await fetchToday();
    expect(fn).toHaveBeenCalledTimes(1);
    expect(fn.mock.calls[0][0]).toBe("/agent/dashboard/today");
    expect(fn.mock.calls[0][1].cache).toBe("no-store");
  });

  it.each([
    ["weekly", "current", "/agent/reports/weekly/current"],
    ["weekly", "previous", "/agent/reports/weekly/previous"],
    ["monthly", "current", "/agent/reports/monthly/current"],
    ["monthly", "previous", "/agent/reports/monthly/previous"],
  ])("reads the %s %s report from %s", async (kind, which, url) => {
    const fn = stubFetch({ status: 200, body: rawReport() });
    await fetchReport(kind, which);
    expect(fn.mock.calls[0][0]).toBe(url);
  });

  it("refuses to build a route from anything else", async () => {
    const fn = stubFetch({ status: 200, body: rawReport() });
    const odd = [["daily", "current"], ["weekly", "next"], ["weekly", "../status"], ["__proto__", "current"], ["today", "0"], ["constructor", "name"], [undefined, undefined]];
    for (const [kind, which] of odd) {
      await expect(fetchReport(kind, which)).rejects.toMatchObject({ kind: "failed" });
    }
    expect(fn).not.toHaveBeenCalled();
  });
});

describe("why a read fails", () => {
  it("unreachable: the request could not be made at all", async () => {
    stubFetch(new TypeError("Failed to fetch"));
    await expect(fetchToday()).rejects.toMatchObject({ name: "AgentError", kind: "unreachable" });
  });

  it.each([404, 502, 503, 504])("unreachable: the dev bridge or server answers %s", async (status) => {
    stubFetch({ status, body: {} });
    await expect(fetchToday()).rejects.toMatchObject({ kind: "unreachable", status });
  });

  it("refused: 403 is what the agent says when it will not give reports", async () => {
    stubFetch({ status: 403, body: null });
    await expect(fetchToday()).rejects.toMatchObject({ kind: "refused", status: 403 });
  });

  it.each([400, 500])("failed: the agent answers %s", async (status) => {
    stubFetch({ status, body: { error: "report_failed" } });
    await expect(fetchReport("weekly", "current")).rejects.toMatchObject({ kind: "failed", status });
  });

  it("malformed: the answer is not JSON (for example the page itself)", async () => {
    stubFetch({ status: 200, notJson: true });
    await expect(fetchToday()).rejects.toMatchObject({ kind: "malformed" });
  });
});

describe("checking what came back", () => {
  it("reads today's data into plain names", () => {
    expect(parseToday(rawToday())).toEqual({
      date: "2026-10-31",
      totalSeconds: 600.5,
      otherSeconds: 100.5,
      platforms: [
        { platform: "instagram", seconds: 300, content: { reels: 3 } },
        { platform: "youtube", seconds: 200, content: { shorts: 1, videos: 2 } },
      ],
    });
  });

  it("reads a report", () => {
    const report = parseReport(rawReport());
    expect(report).toMatchObject({ kind: "Weekly", firstDay: "2026-10-26", lastDay: "2026-11-01", status: "InProgress", totalSeconds: 100, otherSeconds: 40 });
    expect(report.platforms).toEqual([{ platform: "instagram", seconds: 60 }]);
    expect(report.content).toEqual([{ platform: "instagram", activityType: "reel", count: 2, watchSeconds: 30 }]);
    expect(report.days).toEqual([{ date: "2026-10-26", dayOfWeek: "Monday", totalSeconds: 100 }]);
  });

  it("turns a tiny negative rounding error (total minus parts) into 0, but not a real negative", () => {
    expect(parseToday({ ...rawToday(), otherPlatformsSeconds: -1e-9 }).otherSeconds).toBe(0);
    expect(() => parseToday({ ...rawToday(), otherPlatformsSeconds: -5 })).toThrow(AgentError);
  });

  const broken = [
    ["not an object", (r) => null],
    ["a list", (r) => []],
    ["no date", (r) => ({ ...r, date: undefined })],
    ["total is text", (r) => ({ ...r, totalSeconds: "600" })],
    ["total is NaN", (r) => ({ ...r, totalSeconds: NaN })],
    ["platforms is not a list", (r) => ({ ...r, platforms: {} })],
    ["a platform has no name", (r) => ({ ...r, platforms: [{ totalSeconds: 1, content: {} }] })],
    ["a count is not a whole number", (r) => ({ ...r, platforms: [{ platform: "instagram", totalSeconds: 1, content: { reels: 1.5 } }] })],
    ["a count is negative", (r) => ({ ...r, platforms: [{ platform: "instagram", totalSeconds: 1, content: { reels: -1 } }] })],
    ["content is missing", (r) => ({ ...r, platforms: [{ platform: "instagram", totalSeconds: 1 }] })],
  ];
  it.each(broken)("today: refuses %s", (_name, change) => {
    expect(() => parseToday(change(rawToday()))).toThrowError(expect.objectContaining({ kind: "malformed" }));
  });

  const brokenReport = [
    ["no status", (r) => ({ ...r, status: undefined })],
    ["no first day", (r) => ({ ...r, firstDay: "" })],
    ["days is not a list", (r) => ({ ...r, days: null })],
    ["weeks is missing", (r) => ({ ...r, weeks: undefined })],
    ["a content count is text", (r) => ({ ...r, content: [{ platform: "instagram", activityType: "reel", count: "2", watchSeconds: 0 }] })],
    ["a content item has no activity type", (r) => ({ ...r, content: [{ platform: "instagram", count: 2, watchSeconds: 0 }] })],
    ["a day has a bad total", (r) => ({ ...r, days: [{ date: "2026-10-26", dayOfWeek: "Monday", totalSeconds: -3 }] })],
    ["a week has no number", (r) => ({ ...r, weeks: [{ firstDay: "2026-10-01", lastDay: "2026-10-07", totalSeconds: 1 }] })],
  ];
  it.each(brokenReport)("report: refuses %s", (_name, change) => {
    expect(() => parseReport(change(rawReport()))).toThrowError(expect.objectContaining({ kind: "malformed" }));
  });

  it("a read of a broken answer rejects with malformed", async () => {
    stubFetch({ status: 200, body: { nonsense: true } });
    await expect(fetchToday()).rejects.toMatchObject({ kind: "malformed" });
    await expect(fetchReport("monthly", "current")).rejects.toMatchObject({ kind: "malformed" });
  });
});

// ---- the two optional lists: links (titles per platform) and sites ------------------------------------------------------------
// TEST DATA: made-up titles and domains, in the shape of the agent's answer (names from Reports/ReportBreakdowns.cs).
const rawLinks = () => [
  { platform: "instagram", items: [{ title: "Funny Cat", activityType: "reel", seconds: 90, visits: 2 }], untitled: { seconds: 30, visits: 1 }, notListed: { items: 0, seconds: 0, visits: 0 } },
  {
    platform: "youtube",
    items: [{ title: "Slow Cooking", activityType: "video", seconds: 600, visits: 1 }, { title: "Tiny Clip", activityType: "short_video", seconds: 20, visits: 3 }],
    untitled: { seconds: 0, visits: 0 }, notListed: { items: 2, seconds: 50, visits: 3 },
  },
  { platform: "tiktok", items: [], untitled: { seconds: 0, visits: 0 }, notListed: { items: 0, seconds: 0, visits: 0 } },
  { platform: "facebook", items: [], untitled: { seconds: 120, visits: 4 }, notListed: { items: 0, seconds: 0, visits: 0 } },
];
const rawSites = () => ({
  sites: [{ domain: "docs.example.org", seconds: 900, quickVisit: false }, { domain: "quick.example.org", seconds: 120, quickVisit: true }],
  notListed: { sites: 3, seconds: 45 },
  quickVisitSites: 4,
  quickVisitSeconds: 165,
});
const parsedLinks = () => [
  { platform: "instagram", items: [{ title: "Funny Cat", activityType: "reel", seconds: 90, visits: 2 }], untitled: { items: 1, seconds: 30, visits: 1 }, notListed: { items: 0, seconds: 0, visits: 0 } },
  {
    platform: "youtube",
    items: [{ title: "Slow Cooking", activityType: "video", seconds: 600, visits: 1 }, { title: "Tiny Clip", activityType: "short_video", seconds: 20, visits: 3 }],
    untitled: { items: 0, seconds: 0, visits: 0 }, notListed: { items: 2, seconds: 50, visits: 3 },
  },
  { platform: "tiktok", items: [], untitled: { items: 0, seconds: 0, visits: 0 }, notListed: { items: 0, seconds: 0, visits: 0 } },
  { platform: "facebook", items: [], untitled: { items: 4, seconds: 120, visits: 4 }, notListed: { items: 0, seconds: 0, visits: 0 } },
];

describe("universal safe URL pipeline: parseItemUrl", () => {
  it("allows valid https and http URLs", () => {
    expect(parseItemUrl("https://w3schools.com/php/tutorial.asp")).toBe("https://w3schools.com/php/tutorial.asp");
    expect(parseItemUrl("http://example.com/blog/post-1")).toBe("http://example.com/blog/post-1");
  });

  it("strips queries and fragments defensively", () => {
    expect(parseItemUrl("https://example.com/page?query=123&utm=abc")).toBe("https://example.com/page");
    expect(parseItemUrl("https://example.com/page#heading-2")).toBe("https://example.com/page");
  });

  it("rejects masked URLs containing *", () => {
    expect(parseItemUrl("https://chatgpt.com/c/*")).toBeNull();
    expect(parseItemUrl("https://www.instagram.com/reels/*")).toBeNull();
    expect(parseItemUrl("https://www.tiktok.com/@user/video/*")).toBeNull();
  });

  it("rejects non-HTTP(S) schemes", () => {
    expect(parseItemUrl("javascript:alert(1)")).toBeNull();
    expect(parseItemUrl("file:///C:/Users/test/secrets.txt")).toBeNull();
    expect(parseItemUrl("data:text/html,<b>hi</b>")).toBeNull();
    expect(parseItemUrl("chrome://settings")).toBeNull();
  });

  it("rejects URLs with embedded credentials", () => {
    expect(parseItemUrl("https://user:pass@example.com/account")).toBeNull();
  });

  it("rejects invalid, null, empty or non-string inputs", () => {
    expect(parseItemUrl("")).toBeNull();
    expect(parseItemUrl(null)).toBeNull();
    expect(parseItemUrl(undefined)).toBeNull();
    expect(parseItemUrl(12345)).toBeNull();
    expect(parseItemUrl("not-a-url")).toBeNull();
  });

  it("parses links items with and without safe URLs", () => {
    const raw = [
      {
        platform: "w3schools.com",
        items: [
          { title: "PHP Tutorial", activityType: "webpage", seconds: 100, visits: 1, url: "https://www.w3schools.com/php" },
          { title: "Secret Page", activityType: "webpage", seconds: 50, visits: 1, url: "https://www.w3schools.com/private/*" },
          { title: "No URL Page", activityType: "webpage", seconds: 30, visits: 1 },
        ],
        untitled: { seconds: 0, visits: 0 },
        notListed: { items: 0, seconds: 0, visits: 0 },
      },
    ];
    const parsed = parseToday({ ...rawToday(), links: raw });
    const items = parsed.links[0].items;
    expect(items[0].url).toBe("https://www.w3schools.com/php");
    expect(items[1].url).toBeUndefined();
    expect(items[2].url).toBeUndefined();
  });
});

describe("links and sites: optional, and never trusted", () => {
  it("an older agent's answer (no lists) parses exactly as before: the keys are not even there", () => {
    expect(Object.keys(parseToday(rawToday()))).toEqual(["date", "totalSeconds", "otherSeconds", "platforms"]);
    expect(Object.keys(parseReport(rawReport()))).toEqual(["kind", "firstDay", "lastDay", "status", "totalSeconds", "otherSeconds", "platforms", "content", "days", "weeks"]);
  });

  it("reads both lists from today's answer and from a report", () => {
    const today = parseToday({ ...rawToday(), links: rawLinks(), sites: rawSites() });
    const report = parseReport({ ...rawReport(), links: rawLinks(), sites: rawSites() });
    for (const parsed of [today, report]) {
      expect(parsed.links).toEqual(parsedLinks());
      expect(parsed.sites).toEqual({
        sites: [{ domain: "docs.example.org", seconds: 900, quickVisit: false }, { domain: "quick.example.org", seconds: 120, quickVisit: true }],
        notListed: { sites: 3, seconds: 45 },
        quickVisitSites: 4,
        quickVisitSeconds: 165,
      });
    }
  });

  it("each list can be there without the other", () => {
    expect(Object.keys(parseToday({ ...rawToday(), links: rawLinks() }))).toContain("links");
    expect(Object.keys(parseToday({ ...rawToday(), links: rawLinks() }))).not.toContain("sites");
    expect(Object.keys(parseReport({ ...rawReport(), sites: rawSites() }))).toContain("sites");
    expect(Object.keys(parseReport({ ...rawReport(), sites: rawSites() }))).not.toContain("links");
  });

  it("the untitled count is the agent's `items` when it sends one, else its visits", () => {
    const [a, b] = parseToday({
      ...rawToday(),
      links: [
        { platform: "instagram", items: [], untitled: { items: 7, seconds: 1, visits: 2 }, notListed: {} },
        { platform: "youtube", items: [], untitled: { seconds: 1, visits: 5 }, notListed: {} },
      ],
    }).links;
    expect([a.untitled.items, b.untitled.items]).toEqual([7, 5]);
  });

  it.each([
    ["links is text", { links: "x" }],
    ["links is an object", { links: { platform: "instagram" } }],
    ["links is null", { links: null }],
    ["links is a number", { links: 3 }],
    ["sites is a list", { sites: [] }],
    ["sites is text", { sites: "x" }],
    ["sites is null", { sites: null }],
    ["both are nonsense", { links: 1, sites: true }],
  ])("%s: it is left out and the rest still reads", (_name, extra) => {
    const parsed = parseToday({ ...rawToday(), ...extra });
    expect(Object.keys(parsed)).toEqual(["date", "totalSeconds", "otherSeconds", "platforms"]);
  });

  it("a bad entry is dropped on its own and never fails the answer", () => {
    const parsed = parseToday({
      ...rawToday(),
      links: [
        null, 5, "x", { platform: "" }, { platform: 7 },
        {
          platform: "Instagram",
          items: [
            null, "x", {},
            { title: "", activityType: "reel", seconds: 1, visits: 1 },
            { title: "   ", activityType: "reel", seconds: 1, visits: 1 },
            { title: "no seconds", activityType: "reel", visits: 1 },
            { title: "negative", activityType: "reel", seconds: -5, visits: 1 },
            { title: "infinite", activityType: "reel", seconds: Infinity, visits: 1 },
            { title: "text seconds", activityType: "reel", seconds: "5", visits: 1 },
            { title: "half visit", activityType: "reel", seconds: 5, visits: 1.5 },
            { title: "negative visit", activityType: "reel", seconds: 5, visits: -1 },
            { title: "Good One", activityType: "reel", seconds: 5, visits: 1 },
          ],
          untitled: "x", notListed: [],
        },
        { platform: "instagram", items: [{ title: "Second Instagram entry", activityType: "reel", seconds: 1, visits: 1 }] },
      ],
      sites: {
        sites: [null, 4, {}, { domain: "", seconds: 5 }, { domain: "a.example.org" }, { domain: "b.example.org", seconds: -1 }, { domain: "good.example.org", seconds: 5, quickVisit: true }],
        notListed: "x", quickVisitSites: -2, quickVisitSeconds: "x",
      },
    });
    expect(parsed.links).toHaveLength(1);
    expect(parsed.links[0].platform).toBe("instagram");
    expect(parsed.links[0].items.map((i) => i.title)).toEqual(["Good One"]);
    expect(parsed.links[0].untitled).toEqual({ items: 0, seconds: 0, visits: 0 });
    expect(parsed.links[0].notListed).toEqual({ items: 0, seconds: 0, visits: 0 });
    expect(parsed.sites.sites).toEqual([{ domain: "good.example.org", seconds: 5, quickVisit: true }]);
    expect(parsed.sites.notListed).toEqual({ sites: 0, seconds: 0 });
    expect(parsed.sites.quickVisitSites).toBe(1); // not a usable number: counted from the flags the agent set
    expect(parsed.sites.quickVisitSeconds).toBe(5);
  });

  it("only a real `true` makes a site a quick visit, and the threshold is never worked out here", () => {
    const { sites } = parseToday({
      ...rawToday(),
      sites: { sites: [
        { domain: "a.example.org", seconds: 1, quickVisit: "true" }, { domain: "b.example.org", seconds: 1, quickVisit: 1 },
        { domain: "c.example.org", seconds: 1, quickVisit: true }, { domain: "d.example.org", seconds: 100000, quickVisit: true },
        { domain: "e.example.org", seconds: 1, quickVisit: false }, { domain: "f.example.org", seconds: 1 },
      ] },
    });
    expect(sites.sites.map((s) => [s.domain, s.quickVisit])).toEqual([
      ["a.example.org", false], ["b.example.org", false], ["c.example.org", true], ["d.example.org", true], ["e.example.org", false], ["f.example.org", false],
    ]);
  });

  it("text is made plain: control characters, direction overrides and zero-width characters become spaces, then it is cut", () => {
    const { links, sites } = parseToday({
      ...rawToday(),
      links: [{ platform: "youtube", items: [
        { title: "A\u0000B‮txet​x\r\n\tC", activityType: "video", seconds: 1, visits: 1 },
        { title: "x".repeat(500), activityType: "video", seconds: 1, visits: 1 },
        { title: `${"y".repeat(199)}\u{1F600}\u{1F600}`, activityType: "video", seconds: 1, visits: 1 },
      ] }],
      sites: { sites: [{ domain: `${"z".repeat(300)}.example.org`, seconds: 1 }] },
    });
    const titles = links[0].items.map((i) => i.title);
    expect(titles[0]).toBe("A B txet x C");
    expect(titles[1]).toBe("x".repeat(200));
    expect([...titles[2]]).toHaveLength(200);
    expect(titles[2].endsWith("\u{1F600}")).toBe(true); // an emoji is cut whole, never in half
    expect([...sites.sites[0].domain]).toHaveLength(120);
  });

  it("markup in a title is kept as the same text: it is only ever shown as text, never changed into something else", () => {
    const { links } = parseToday({ ...rawToday(), links: [{ platform: "youtube", items: [{ title: "<script>alert(1)</script><img src=x onerror=alert(1)>", activityType: "video", seconds: 1, visits: 1 }] }] });
    expect(links[0].items[0].title).toBe("<script>alert(1)</script><img src=x onerror=alert(1)>");
  });

  it("the numbers of the lists are bounded: 50 items per platform, 300 sites", () => {
    const items = Array.from({ length: 100 }, (_, i) => ({ title: `T${i}`, activityType: "video", seconds: 1, visits: 1 }));
    const many = Array.from({ length: 500 }, (_, i) => ({ domain: `s${i}.example.org`, seconds: 1 }));
    const parsed = parseToday({ ...rawToday(), links: [{ platform: "youtube", items }], sites: { sites: many } });
    expect(parsed.links[0].items).toHaveLength(50);
    expect(parsed.sites.sites).toHaveLength(300);
  });

  it("a read returns the lists, and an answer with garbage lists is still an ordinary answer", async () => {
    stubFetch({ status: 200, body: { ...rawToday(), links: rawLinks(), sites: rawSites() } });
    expect((await fetchToday()).links).toEqual(parsedLinks());
    stubFetch({ status: 200, body: { ...rawReport(), links: { nonsense: true }, sites: [1, 2, 3] } });
    const report = await fetchReport("weekly", "current");
    expect(report.totalSeconds).toBe(100);
    expect(report).not.toHaveProperty("links");
    expect(report).not.toHaveProperty("sites");
  });
});

// ---- served by the agent: the access token in the page ---------------------------------------------------------------------
// TEST DATA: made-up tokens with the shape of the agent's (43 characters of A-Z a-z 0-9 _ -). They belong to nothing.
const TOKEN = "T0kenT0kenT0kenT0kenT0kenT0kenT0kenT0kenT0k";
const OTHER_TOKEN = "N3wT0kenN3wT0kenN3wT0kenN3wT0kenN3wT0ken";
const TAG = 'meta[name="dla-ui-token"]';

function setTokenTag(content) {
  const meta = document.createElement("meta");
  meta.setAttribute("name", "dla-ui-token");
  if (content !== undefined) meta.setAttribute("content", content);
  document.head.append(meta);
  return meta;
}

const ALL_ROUTES = [
  ["today", () => fetchToday(), "/dashboard/today"],
  ["weekly current", () => fetchReport("weekly", "current"), "/reports/weekly/current"],
  ["weekly previous", () => fetchReport("weekly", "previous"), "/reports/weekly/previous"],
  ["monthly current", () => fetchReport("monthly", "current"), "/reports/monthly/current"],
  ["monthly previous", () => fetchReport("monthly", "previous"), "/reports/monthly/previous"],
];
const headerNames = (call) => Object.keys(call[1].headers).map((h) => h.toLowerCase());

describe("served by the agent: the token in the page's meta tag", () => {
  afterEach(() => document.head.querySelectorAll(TAG).forEach((m) => m.remove()));

  it.each(ALL_ROUTES)("%s: sends the tag's value as X-DLA-UI-Token, to a relative address on the page's own origin", async (_name, read, route) => {
    setTokenTag(TOKEN);
    const fn = stubFetch({ status: 200, body: route === "/dashboard/today" ? rawToday() : rawReport() });
    await read();
    const [url, options] = fn.mock.calls[0];
    expect(url).toBe(route); // not /agent/..., which only the dev server answers
    expect(url).toMatch(/^\/[^/]/); // relative to the page's own address: no scheme, no host, not protocol-relative
    expect(url).not.toMatch(/:\/\/|\/\//);
    expect(options.headers).toEqual({ Accept: "application/json", "X-DLA-UI-Token": TOKEN });
    expect(options.cache).toBe("no-store");
    expect(options.credentials).toBe("omit");
  });

  it("asks exactly the five routes, each once, and nothing else", async () => {
    setTokenTag(TOKEN);
    const fn = vi.fn(async (url) => ({ ok: true, status: 200, json: async () => (url === "/dashboard/today" ? rawToday() : rawReport()) }));
    vi.stubGlobal("fetch", fn);
    for (const [, read] of ALL_ROUTES) await read();
    expect(fn.mock.calls.map((c) => c[0])).toEqual(ALL_ROUTES.map((r) => r[2]));
    expect(fn.mock.calls.every((c) => c[1].headers["X-DLA-UI-Token"] === TOKEN)).toBe(true);
  });

  it("trims spaces around the value", async () => {
    setTokenTag(`  ${TOKEN}\n`);
    const fn = stubFetch({ status: 200, body: rawToday() });
    await fetchToday();
    expect(fn.mock.calls[0][1].headers["X-DLA-UI-Token"]).toBe(TOKEN);
  });

  it.each([
    ["no tag at all", null],
    ["a tag with no content attribute", undefined],
    ["an empty tag", ""],
    ["a tag with only spaces", "   "],
  ])("%s: no token header, and the development address /agent/... as before", async (_name, content) => {
    if (content !== null) setTokenTag(content);
    const fn = stubFetch({ status: 200, body: rawToday() });
    await fetchToday();
    const call = fn.mock.calls[0];
    expect(call[0]).toBe("/agent/dashboard/today");
    expect(headerNames(call)).toEqual(["accept"]);
    expect(call[1].headers).toEqual({ Accept: "application/json" });
  });

  it.each([
    ["too short", "abc"],
    ["a space inside", "T0kenT0kenT0ken T0kenT0kenT0ken"],
    ["a quote", `T0kenT0kenT0kenT0kenT0ken"><script>`],
    ["a line break", "T0kenT0kenT0kenT0ken\r\nX-Evil: 1"],
    ["a non-ASCII letter", "T0kenT0kenT0kenT0kenT0kenT0kenÉ"],
    ["too long", "a".repeat(129)],
  ])("a value that does not look like a token (%s) is never put into a header", async (_name, content) => {
    setTokenTag(content);
    const fn = stubFetch({ status: 200, body: rawToday() });
    await fetchToday();
    expect(fn.mock.calls[0][0]).toBe("/agent/dashboard/today");
    expect(headerNames(fn.mock.calls[0])).toEqual(["accept"]);
  });

  it("reads the page at every request: a changed or removed tag is followed, nothing is remembered", async () => {
    const meta = setTokenTag(TOKEN);
    const fn = stubFetch({ status: 200, body: rawToday() });
    await fetchToday();
    meta.setAttribute("content", OTHER_TOKEN);
    await fetchToday();
    meta.remove();
    await fetchToday();
    expect(fn.mock.calls.map((c) => c[1].headers["X-DLA-UI-Token"])).toEqual([TOKEN, OTHER_TOKEN, undefined]);
    expect(fn.mock.calls.map((c) => c[0])).toEqual(["/dashboard/today", "/dashboard/today", "/agent/dashboard/today"]);
  });

  it("a 403 is still 'refused', with the token sent", async () => {
    setTokenTag(TOKEN);
    stubFetch({ status: 403, body: null });
    await expect(fetchToday()).rejects.toMatchObject({ name: "AgentError", kind: "refused", status: 403 });
  });

  describe("the token never leaks", () => {
    const answers = [
      ["refused (403)", { status: 403, body: null }],
      ["failed (500)", { status: 500, body: { error: "report_failed" } }],
      ["unreachable (502)", { status: 502, body: {} }],
      ["malformed (not JSON)", { status: 200, notJson: true }],
      ["malformed (not a report)", { status: 200, body: { nonsense: true } }],
      ["unreachable (the browser's own error carries the token in its text)", new TypeError(`Failed to fetch ${TOKEN}`)],
    ];

    it.each(answers)("an error is built only from its kind and status: %s", async (_name, answer) => {
      setTokenTag(TOKEN);
      stubFetch(answer);
      const error = await fetchToday().catch((e) => e);
      expect(error).toBeInstanceOf(AgentError);
      const everything = [error.message, error.name, error.kind, String(error.status), String(error), error.stack, JSON.stringify({ ...error }), Object.getOwnPropertyNames(error).map((n) => String(error[n])).join("|")].join("\n");
      expect(everything).not.toContain(TOKEN);
    });

    it("nothing is logged, stored or left on the page", async () => {
      const spies = ["log", "info", "warn", "error", "debug"].map((m) => vi.spyOn(console, m).mockImplementation(() => {}));
      setTokenTag(TOKEN);
      for (const [, answer] of answers) {
        stubFetch(answer);
        await fetchToday().catch(() => {});
      }
      stubFetch({ status: 200, body: rawToday() });
      await fetchToday();

      const logged = spies.flatMap((s) => s.mock.calls).flat().map((a) => String(a?.stack ?? a));
      expect(logged.join("\n")).not.toContain(TOKEN);
      expect(JSON.stringify({ ...window.localStorage })).not.toContain(TOKEN);
      expect(JSON.stringify({ ...window.sessionStorage })).not.toContain(TOKEN);
      expect(document.cookie).not.toContain(TOKEN);
      expect(document.body.innerHTML).not.toContain(TOKEN);
      expect(document.title).not.toContain(TOKEN);
      expect(document.head.querySelector(TAG)?.getAttribute("content")).toBe(TOKEN); // only the page's own tag still holds it
      spies.forEach((s) => s.mockRestore());
    });
  });
});

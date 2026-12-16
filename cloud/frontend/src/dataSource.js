// The ONE place that reads data. Everything on the screens comes from here, and everything here comes from the
// Digital Life Analyzer agent on this PC (GET /dashboard/today and the four GET /reports/... routes).
//
// Two ways the page reaches the agent, both on the page's OWN address (relative URLs, never a full http address):
//
//  1. Served by the agent (the real thing). The agent serves this page on its own local address and puts
//     <meta name="dla-ui-token" content="..."> in index.html. The page asks /dashboard/today and /reports/... on that same
//     address and sends the meta tag's value in the X-DLA-UI-Token header. The value is read from the page at the moment of
//     each request and is never logged, stored, copied into an error or shown.
//  2. Development (npm run dev). There is no meta tag. The page asks /agent/..., the Vite dev server forwards that to the agent
//     (see dev/agentBridge.js; it adds the access token itself, which this code never sees) and no token header is sent.
//
// So the meta tag decides: a page that has a usable token is being served by the agent, and a page without one is not.

export const AGENT_BASE = "/agent"; // development: the Vite dev server forwards it
const SERVED_BASE = ""; // served by the agent: the routes are on the page's own address

// The meta tag the agent adds, and the header the agent reads. Nothing else in the browser code names them.
const TOKEN_META = "dla-ui-token";
const TOKEN_HEADER = "X-DLA-UI-Token";
// What the agent's token looks like (43 base64url characters). Anything else is treated as "no token", which also keeps
// a strange value from ever being put into a header.
const TOKEN_SHAPE = /^[A-Za-z0-9_-]{16,128}$/;

// The exact routes. Nothing else is ever requested, and nothing from the user is put into a path.
const TODAY_ROUTE = "/dashboard/today";
const REPORT_ROUTES = {
  weekly: { current: "/reports/weekly/current", previous: "/reports/weekly/previous" },
  monthly: { current: "/reports/monthly/current", previous: "/reports/monthly/previous" },
};

/**
 * Why a read failed, in the screens' words:
 *   unreachable  the app on this PC did not answer (not running, or nothing behind /agent)
 *   refused      it answered 403: no consent yet, tracking stopped, or the dev access token is missing or out of date
 *   failed       it answered with an error
 *   malformed    it answered, but not with a report
 */
export class AgentError extends Error {
  constructor(kind, status = null) {
    super(kind);
    this.name = "AgentError";
    this.kind = kind;
    this.status = status;
  }
}

/** The token in the page's meta tag, or null (no tag, an empty one, or one that does not look like a token). Never throws. */
function pageToken() {
  try {
    const content = document.querySelector(`meta[name="${TOKEN_META}"]`)?.getAttribute("content")?.trim();
    return content && TOKEN_SHAPE.test(content) ? content : null;
  } catch {
    return null;
  }
}

async function getJson(route) {
  let response;
  try {
    const token = pageToken(); // read now, used for this one request, kept nowhere
    const headers = { Accept: "application/json" };
    if (token) headers[TOKEN_HEADER] = token;
    // credentials "omit": no cookie that another local program set for this host can ride along (the agent refuses a repeated or oversized header block)
    response = await fetch(`${token ? SERVED_BASE : AGENT_BASE}${route}`, { cache: "no-store", credentials: "omit", headers });
  } catch {
    throw new AgentError("unreachable");
  }
  if (response.status === 403) throw new AgentError("refused", 403);
  if ([404, 502, 503, 504].includes(response.status)) throw new AgentError("unreachable", response.status);
  if (!response.ok) throw new AgentError("failed", response.status);
  try {
    return await response.json();
  } catch {
    throw new AgentError("malformed", response.status); // for example the page itself, when nothing is behind /agent
  }
}

// ---- checking what came back ---------------------------------------------------------------------------------------

const bad = () => new AgentError("malformed");
const isObject = (v) => v !== null && typeof v === "object" && !Array.isArray(v);
const isText = (v) => typeof v === "string" && v.length > 0;
const isSeconds = (v) => typeof v === "number" && Number.isFinite(v);
const isCount = (v) => Number.isInteger(v) && v >= 0;
// Floating point can leave -0.0000001 where the parts are subtracted from the total; a real negative is a bad answer.
const seconds = (v) => {
  if (!isSeconds(v) || v < -0.001) throw bad();
  return Math.max(0, v);
};
const list = (v) => {
  if (!Array.isArray(v)) throw bad();
  return v;
};

// ---- the two optional lists: links (titles per platform) and sites ------------------------------------------------------
//
// The agent adds `links` and `sites` to the report answers. An older agent does not send them, so both are OPTIONAL: when a
// list is missing or is not the shape described here it is left out (the key is not even present), and the numbers above are
// shown as before. Everything in them is untrusted text (a page title, a domain): it is cleaned here, kept short, and is only
// ever shown as plain text. A bad entry is dropped on its own; it never fails the whole answer.

const MAX_TITLE_CHARS = 200;
const MAX_DOMAIN_CHARS = 120;
const MAX_ITEMS = 50; // the agent lists up to 50 per platform
const MAX_PLATFORMS = 100; // the 4 platforms plus website links
const MAX_SITES = 300; // the agent lists 100
const MAX_URL_CHARS = 2048;
// Control characters, zero-width characters and the text-direction overrides (which can make text read in another order).
const UNSAFE_TEXT = /[\u0000-\u001f\u007f-\u009f\u200b-\u200f\u202a-\u202e\u2066-\u2069\ufeff]/g;

/** Plain, short, single-line text; "" for anything that is not a string. */
function cleanText(value, max) {
  if (typeof value !== "string") return "";
  return [...value.replace(UNSAFE_TEXT, " ").replace(/\s+/g, " ").trim()].slice(0, max).join("");
}

/**
 * Validates and normalises a URL from the agent. Returns the safe URL string, or null when the URL
 * is absent, non-HTTP(S), contains masked segments (*), carries credentials, or is otherwise unsafe.
 * Query strings and fragments are stripped defensively here as well.
 */
export function parseItemUrl(raw) {
  if (typeof raw !== "string" || raw.length === 0) return null;
  // Must be http or https only
  if (!/^https?:\/\//i.test(raw)) return null;
  // Must not contain masked segments
  if (raw.includes("*")) return null;
  try {
    const u = new URL(raw);
    // Reject non-HTTP(S) schemes (redundant but defensive)
    if (u.protocol !== "https:" && u.protocol !== "http:") return null;
    // Reject URLs with embedded credentials
    if (u.username || u.password) return null;
    // Return origin + path only (strips any remaining query/fragment)
    return (u.origin + u.pathname).slice(0, MAX_URL_CHARS);
  } catch {
    return null;
  }
}

const plainSeconds = (v) => (Number.isFinite(v) && v >= 0 ? v : null);

/** { items, seconds, visits } from the agent's `untitled` / `notListed` object; zeros when it is not usable. */
function parseRemainder(raw) {
  if (!isObject(raw)) return { items: 0, seconds: 0, visits: 0 };
  const visits = isCount(raw.visits) ? raw.visits : 0;
  // The agent's `untitled` has no `items`, only visits (the sum of content_count), which is the number of items it stands for.
  return { items: isCount(raw.items) ? raw.items : visits, seconds: plainSeconds(raw.seconds) ?? 0, visits };
}

function parseLinks(raw) {
  if (!Array.isArray(raw)) return null;
  const platforms = [];
  for (const entry of raw.slice(0, MAX_PLATFORMS)) {
    const platform = cleanText(isObject(entry) ? entry.platform : "", 30).toLowerCase();
    if (!platform || platforms.some((p) => p.platform === platform)) continue;
    const items = [];
    for (const item of Array.isArray(entry.items) ? entry.items.slice(0, MAX_ITEMS) : []) {
      if (!isObject(item)) continue;
      const title = cleanText(item.title, MAX_TITLE_CHARS);
      const itemSeconds = plainSeconds(item.seconds);
      if (!title || itemSeconds === null || !isCount(item.visits)) continue;
      const url = parseItemUrl(item.url);
      items.push({
        title,
        activityType: cleanText(item.activityType, 30),
        seconds: itemSeconds,
        visits: item.visits,
        ...(url ? { url } : {}),
      });
    }
    platforms.push({ platform, items, untitled: parseRemainder(entry.untitled), notListed: parseRemainder(entry.notListed) });
  }
  return platforms;
}

function parseSites(raw) {
  if (!isObject(raw)) return null;
  const sites = [];
  for (const site of Array.isArray(raw.sites) ? raw.sites.slice(0, MAX_SITES) : []) {
    if (!isObject(site)) continue;
    const domain = cleanText(site.domain, MAX_DOMAIN_CHARS);
    const siteSeconds = plainSeconds(site.seconds);
    if (!domain || siteSeconds === null) continue;
    const item = { domain, seconds: siteSeconds, quickVisit: site.quickVisit === true };
    if (typeof site.url === "string") item.url = site.url;
    if (Array.isArray(site.urls)) item.urls = site.urls;
    if (site.links) item.links = site.links;
    sites.push(item); // the agent decides what is quick
  }
  const flagged = sites.filter((s) => s.quickVisit);
  const rest = isObject(raw.notListed) ? raw.notListed : {};
  return {
    sites,
    notListed: { sites: isCount(rest.sites) ? rest.sites : 0, seconds: plainSeconds(rest.seconds) ?? 0 },
    quickVisitSites: isCount(raw.quickVisitSites) ? raw.quickVisitSites : flagged.length,
    quickVisitSeconds: plainSeconds(raw.quickVisitSeconds) ?? flagged.reduce((sum, s) => sum + s.seconds, 0),
  };
}

const MAX_ACTIVITY_CATEGORIES = 20;
const MAX_ACTIVITY_PERIODS = 100;

function parseActivity(raw) {
  if (!isObject(raw)) return null;
  const totalSeconds = plainSeconds(raw.totalSeconds);
  if (totalSeconds === null || !isCount(raw.periodCount)) return null;

  const excludedCount = isCount(raw.excludedCount) ? raw.excludedCount : 0;
  const excludedSeconds = plainSeconds(raw.excludedSeconds) ?? 0;

  const categories = [];
  for (const c of Array.isArray(raw.categories) ? raw.categories.slice(0, MAX_ACTIVITY_CATEGORIES) : []) {
    if (!isObject(c)) continue;
    const category = cleanText(c.category, 60);
    const sec = plainSeconds(c.seconds);
    if (!category || sec === null || !isCount(c.periodCount)) continue;
    categories.push({ category, seconds: sec, periodCount: c.periodCount });
  }

  const periods = [];
  for (const p of Array.isArray(raw.periods) ? raw.periods.slice(0, MAX_ACTIVITY_PERIODS) : []) {
    if (!isObject(p)) continue;
    const id = cleanText(p.id, 64);
    const start = cleanText(p.start, 40);
    const end = cleanText(p.end, 40);
    const durationSeconds = plainSeconds(p.durationSeconds);
    const status = cleanText(p.status, 24);
    if (!id || !start || !end || durationSeconds === null || !status) continue;
    const isExcluded = status === "excluded";
    periods.push({
      id,
      start,
      end,
      durationSeconds,
      category: isExcluded ? "Other / Unknown" : cleanText(p.category, 60) || "Other / Unknown",
      evidenceState: isExcluded ? "missing" : cleanText(p.evidenceState, 24) || "missing",
      status,
      method: cleanText(p.method, 24) || "rules",
      appProcess: isExcluded ? null : (cleanText(p.appProcess, 80) || null),
      hasMedia: !isExcluded && p.hasMedia === true,
    });
  }

  return { totalSeconds, periodCount: raw.periodCount, excludedCount, excludedSeconds, categories, periods };
}

// The times tracking was off (contracts/tracking-gap.schema.json). `end` is null while it is still off.
const GAP_REASONS = new Set(["stopped", "extension_silent", "paused", "app_quit", "app_stopped"]);
const MAX_GAPS = 100;

function parseGaps(raw) {
  if (!Array.isArray(raw)) return null;
  const gaps = [];
  for (const g of raw.slice(-MAX_GAPS)) {
    if (!isObject(g) || !GAP_REASONS.has(g.reason)) continue;
    const start = Date.parse(g.start);
    const end = g.end === null || g.end === undefined ? null : Date.parse(g.end);
    if (!Number.isFinite(start) || (end !== null && !(end >= start))) continue;
    gaps.push({ start, end, reason: g.reason, browser: g.browser === "chrome" || g.browser === "edge" ? g.browser : null });
  }
  return gaps.length > 0 ? gaps : null;
}

/** `{ links }`, `{ sites }`, `{ activity }`, `{ trackingGaps }`: only what is present and usable. Spread into the parsed answer. */
function parseLists(raw) {
  const links = parseLinks(raw.links);
  const sites = parseSites(raw.sites);
  const activity = parseActivity(raw.activity);
  const trackingGaps = parseGaps(raw.trackingGaps);
  return { ...(links ? { links } : {}), ...(sites ? { sites } : {}), ...(activity ? { activity } : {}), ...(trackingGaps ? { trackingGaps } : {}) };
}

export function parseToday(raw) {
  if (!isObject(raw) || !isText(raw.date)) throw bad();
  return {
    date: raw.date,
    totalSeconds: seconds(raw.totalSeconds),
    otherSeconds: seconds(raw.otherPlatformsSeconds),
    platforms: list(raw.platforms).map((p) => {
      if (!isObject(p) || !isText(p.platform) || !isObject(p.content)) throw bad();
      const content = {};
      for (const [key, value] of Object.entries(p.content)) {
        if (!isCount(value)) throw bad();
        content[key] = value;
      }
      return { platform: p.platform, seconds: seconds(p.totalSeconds), content };
    }),
    ...parseLists(raw),
  };
}

export function parseReport(raw) {
  if (!isObject(raw) || !isText(raw.kind) || !isText(raw.firstDay) || !isText(raw.lastDay) || !isText(raw.status)) throw bad();
  return {
    kind: raw.kind,
    firstDay: raw.firstDay,
    lastDay: raw.lastDay,
    status: raw.status,
    totalSeconds: seconds(raw.totalSeconds),
    otherSeconds: seconds(raw.otherPlatformsSeconds),
    platforms: list(raw.platforms).map((p) => {
      if (!isObject(p) || !isText(p.platform)) throw bad();
      return { platform: p.platform, seconds: seconds(p.seconds) };
    }),
    content: list(raw.content).map((c) => {
      if (!isObject(c) || !isText(c.platform) || !isText(c.activityType) || !isCount(c.count)) throw bad();
      return { platform: c.platform, activityType: c.activityType, count: c.count, watchSeconds: seconds(c.watchSeconds) };
    }),
    days: list(raw.days).map((d) => {
      if (!isObject(d) || !isText(d.date)) throw bad();
      return { date: d.date, dayOfWeek: typeof d.dayOfWeek === "string" ? d.dayOfWeek : "", totalSeconds: seconds(d.totalSeconds) };
    }),
    weeks: list(raw.weeks).map((w) => {
      if (!isObject(w) || !isCount(w.number) || !isText(w.firstDay) || !isText(w.lastDay)) throw bad();
      return { number: w.number, firstDay: w.firstDay, lastDay: w.lastDay, totalSeconds: seconds(w.totalSeconds) };
    }),
    ...parseLists(raw),
  };
}

// ---- what the screens call -------------------------------------------------------------------------------------------

/** Today's platform times and content counts. */
export async function fetchToday() {
  return parseToday(await getJson(TODAY_ROUTE));
}

/** A weekly or monthly report. `kind` is "weekly" or "monthly"; `which` is "current" or "previous". */
export async function fetchReport(kind, which) {
  const known = Object.hasOwn(REPORT_ROUTES, kind) && Object.hasOwn(REPORT_ROUTES[kind], which);
  if (!known) throw new AgentError("failed");
  return parseReport(await getJson(REPORT_ROUTES[kind][which]));
}

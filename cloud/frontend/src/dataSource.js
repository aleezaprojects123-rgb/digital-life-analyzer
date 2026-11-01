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
 *   refused      it answered 403: no consent yet, tracking paused, or the dev access token is missing or out of date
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

// Turns the agent's report data into what the screens show. Pure functions: every number comes from the data passed in.
// The only fixed things here are names, icons and colours of the four supported platforms.

import { countWord, daysBetween, formatDuration, formatDurationShort } from "./format.js";

export const PLATFORM_NAMES = {
  instagram: "Instagram",
  youtube: "YouTube",
  tiktok: "TikTok",
  facebook: "Facebook",
};

export const PLATFORM_DOMAINS = Object.freeze({
  youtube: "youtube.com",
  instagram: "instagram.com",
  tiktok: "tiktok.com",
  facebook: "facebook.com",
});

export const DOMAIN_TO_PLATFORM = Object.freeze({
  "youtube.com": "youtube",
  "www.youtube.com": "youtube",
  "m.youtube.com": "youtube",
  "youtu.be": "youtube",
  "instagram.com": "instagram",
  "www.instagram.com": "instagram",
  "tiktok.com": "tiktok",
  "www.tiktok.com": "tiktok",
  "facebook.com": "facebook",
  "www.facebook.com": "facebook",
  "m.facebook.com": "facebook",
  "web.facebook.com": "facebook",
});

// Generic shapes, not brand logos.
export const PLATFORM_ICONS = { instagram: "◎", youtube: "▶", tiktok: "♪", facebook: "◈" };
export const OTHER_ICON = "▦";

// What each platform's content is called, in the order it is shown. The keys are the ones of GET /dashboard/today.
const CONTENT_WORDS = {
  instagram: [["reels", "reel"]],
  youtube: [["shorts", "short"], ["videos", "video"]],
  tiktok: [["videos", "video"]],
  facebook: [["reels", "reel"]],
};

// The agent's report lists content as (platform, activityType). This is how that maps to the same keys.
const REPORT_CONTENT_KEY = {
  "instagram/reel": "reels",
  "youtube/short_video": "shorts",
  "youtube/video": "videos",
  "tiktok/short_video": "videos",
  "facebook/reel": "reels",
};

// A short label for the agent's activity types of content. Anything else (the text is untrusted) is just "Item".
const ACTIVITY_LABELS = { video: "Video", short_video: "Short", reel: "Reel" };

export function activityLabel(activityType) {
  return Object.hasOwn(ACTIVITY_LABELS, activityType) ? ACTIVITY_LABELS[activityType] : "Item";
}

/** Colours of the donut, in the order of the platforms and then "Other". They are CSS variables of the theme. */
export const DONUT_COLORS = ["var(--accent)", "var(--teal)", "var(--purple)", "var(--pink)", "#9ca9bb"];

export function platformName(platform) {
  return PLATFORM_NAMES[platform] ?? platform.charAt(0).toUpperCase() + platform.slice(1);
}

/** The counts of a platform in words, for example "<n> reels"; YouTube's shorts and videos are shown separately. */
export function contentText(platform, content) {
  const words = CONTENT_WORDS[platform];
  if (!words) return "";
  return words.map(([key, singular]) => countWord(content[key] ?? 0, singular)).join(" · ");
}

export const QUALIFYING_CARD_SECONDS = 5 * 60; // 300 seconds (5 minutes)

const KNOWN_SITE_NAMES = {
  "chatgpt.com": "ChatGPT",
  "chatgpt": "ChatGPT",
  "openai.com": "OpenAI",
  "claude.ai": "Claude",
  "claude": "Claude",
  "anthropic.com": "Anthropic",
  "w3schools.com": "W3Schools",
  "w3schools": "W3Schools",
  "github.com": "GitHub",
  "github": "GitHub",
  "stackoverflow.com": "Stack Overflow",
  "stackoverflow": "Stack Overflow",
  "reddit.com": "Reddit",
  "reddit": "Reddit",
  "google.com": "Google",
  "google": "Google",
};

export function formatSiteName(domainOrName) {
  if (!domainOrName) return "";
  const key = domainOrName.toLowerCase().trim();
  if (KNOWN_SITE_NAMES[key]) return KNOWN_SITE_NAMES[key];
  return domainOrName.replace(/^www\./i, "");
}

/**
 * The agent's titles list of one platform or website (see dataSource.js), as `{ links }` to spread into its card, or `{}` when none.
 */
function linksOf(links, target) {
  if (!Array.isArray(links) || !target) return {};
  const t = target.toLowerCase();
  const found = links.find((l) => {
    const p = (l.platform || l.domain || l.name || "").toLowerCase();
    return p === t || p === t.replace(/^www\./, "") || t === p.replace(/^www\./, "");
  });
  return found ? { links: found } : {};
}

/** Cards for the top dashboard row. Only applications and websites with usage >= 5 minutes (300s) appear. */
export function cardsFromToday(today) {
  const cards = [];

  // 1. Qualifying platforms (>= 5 minutes / >= 300 seconds)
  for (const p of today.platforms ?? []) {
    const sec = p.seconds ?? p.totalSeconds ?? 0;
    if (sec >= QUALIFYING_CARD_SECONDS) {
      cards.push({
        key: p.platform,
        name: platformName(p.platform),
        icon: PLATFORM_ICONS[p.platform] ?? OTHER_ICON,
        seconds: sec,
        detail: contentText(p.platform, p.content),
        content: p.content ?? {},
        ...linksOf(today.links, p.platform),
      });
    }
  }

  // 2. Qualifying individual websites (>= 5 minutes / >= 300 seconds)
  const rawSites = Array.isArray(today.sites)
    ? today.sites
    : Array.isArray(today.sites?.sites)
    ? today.sites.sites
    : Array.isArray(today.websites)
    ? today.websites
    : [];

  for (const s of rawSites) {
    const sec = s.seconds ?? s.totalSeconds ?? 0;
    if (s && sec >= QUALIFYING_CARD_SECONDS) {
      const key = s.domain || s.key || s.name;
      if (!cards.some((c) => c.key?.toLowerCase() === key?.toLowerCase())) {
        cards.push({
          key,
          name: s.name || formatSiteName(key),
          icon: PLATFORM_ICONS[key.toLowerCase()] ?? OTHER_ICON,
          seconds: sec,
          detail: s.detail ?? "",
          content: s.content ?? {},
          ...linksOf(today.links, key),
        });
      }
    }
  }

  // 3. Dynamic descending sort by actual usage time
  cards.sort((a, b) => b.seconds - a.seconds);
  return cards;
}

/**
 * Resolves all sites and platforms that qualify for Quick Visits (< 300 seconds, and > 0 seconds).
 * Universal rule: any website or platform with visit duration > 0 and < 300s appears in Quick Visits.
 * Excludes visits with 0 seconds and visits >= 300 seconds (which appear in Main Cards).
 * Deduplicates by domain and sorts descending by seconds.
 */
export function resolveQuickSites(sites, platforms) {
  const result = [];
  const existingDomains = new Set();

  const rawSites = Array.isArray(sites)
    ? sites
    : Array.isArray(sites?.sites)
    ? sites.sites
    : [];

  // 1. Existing ordinary sites from sites
  for (const s of rawSites) {
    if (!s) continue;
    const sec = s.seconds ?? s.totalSeconds ?? 0;
    const isQuick = sec > 0 && (s.quickVisit === true || (s.quickVisit === undefined && sec < QUALIFYING_CARD_SECONDS));
    if (isQuick) {
      const d = (s.domain || s.name || s.key || "").toLowerCase();
      result.push(s);
      if (d) existingDomains.add(d);
    }
  }

  // 2. Sub-5-minute platform visits (1 to 299 seconds)
  const rawPlatforms = Array.isArray(platforms)
    ? platforms
    : Array.isArray(sites?.platforms)
    ? sites.platforms
    : [];

  for (const p of rawPlatforms) {
    if (!p) continue;
    const sec = p.seconds ?? p.totalSeconds ?? 0;
    if (sec > 0 && sec < QUALIFYING_CARD_SECONDS) {
      const platKey = (p.platform || p.name || "").toLowerCase();
      const domain = PLATFORM_DOMAINS[platKey] ?? (platKey.includes(".") ? platKey : `${platKey}.com`);
      if (!existingDomains.has(domain.toLowerCase())) {
        existingDomains.add(domain.toLowerCase());
        result.push({
          domain,
          seconds: sec,
          quickVisit: true,
          platform: platKey,
          ...(p.links ? { links: p.links } : {}),
        });
      }
    }
  }

  // Descending sort by duration, tie-break by domain
  result.sort((a, b) => {
    const secA = a.seconds ?? a.totalSeconds ?? 0;
    const secB = b.seconds ?? b.totalSeconds ?? 0;
    return secB - secA || (a.domain || "").localeCompare(b.domain || "");
  });

  return result;
}

/** Cards from a weekly or monthly report: only applications and websites with usage >= 5 minutes (300s) appear. */
export function cardsFromReport(report) {
  const cards = [];

  // 1. Qualifying platforms (>= 5 minutes / >= 300 seconds)
  for (const p of report.platforms ?? []) {
    const sec = p.seconds ?? p.totalSeconds ?? 0;
    if (sec >= QUALIFYING_CARD_SECONDS) {
      const content = {};
      for (const stat of report.content ?? []) {
        const key = REPORT_CONTENT_KEY[`${stat.platform}/${stat.activityType}`];
        if (stat.platform === p.platform && key) content[key] = (content[key] ?? 0) + stat.count;
      }
      cards.push({
        key: p.platform,
        name: platformName(p.platform),
        icon: PLATFORM_ICONS[p.platform] ?? OTHER_ICON,
        seconds: sec,
        detail: contentText(p.platform, content),
        content,
        ...linksOf(report.links, p.platform),
      });
    }
  }

  // 2. Qualifying individual websites (>= 5 minutes / >= 300 seconds)
  const rawSites = Array.isArray(report.sites)
    ? report.sites
    : Array.isArray(report.sites?.sites)
    ? report.sites.sites
    : Array.isArray(report.websites)
    ? report.websites
    : [];

  for (const s of rawSites) {
    const sec = s.seconds ?? s.totalSeconds ?? 0;
    if (s && sec >= QUALIFYING_CARD_SECONDS) {
      const key = s.domain || s.key || s.name;
      if (!cards.some((c) => c.key?.toLowerCase() === key?.toLowerCase())) {
        cards.push({
          key,
          name: s.name || formatSiteName(key),
          icon: PLATFORM_ICONS[key.toLowerCase()] ?? OTHER_ICON,
          seconds: sec,
          detail: s.detail ?? "",
          content: s.content ?? {},
          ...linksOf(report.links, key),
        });
      }
    }
  }

  // 3. Dynamic descending sort by actual usage time
  cards.sort((a, b) => b.seconds - a.seconds);
  return cards;
}

/** All content counted on the cards (reels, shorts and videos together). */
export function totalContent(cards) {
  return cards.reduce((sum, card) => sum + Object.values(card.content).reduce((a, b) => a + b, 0), 0);
}

/** "<n> items in <time>", built from the real totals. null (so the line is hidden) when nothing was counted. */
export function highlightText(cards, totalSeconds) {
  const items = totalContent(cards);
  if (!(items > 0)) return null;
  return `${countWord(items, "item")} in ${formatDuration(totalSeconds)}`;
}

// The bar charts have a FIXED real-time scale: a full-height bar is the most time that fits in what the bar stands for,
// whatever the data says. So a few minutes is always a tiny bar and 12 hours of a day is always half the chart.
/** One bar of the weekly chart is one day: 24 hours. */
export const WEEKLY_CHART_CAPACITY_SECONDS = 24 * 60 * 60;
/** One bar of the monthly chart is one week block (7 days): 168 hours. */
export const MONTHLY_CHART_CAPACITY_SECONDS = 7 * 24 * 60 * 60;
/** The labelled gridlines, as fractions of the capacity: 0, a quarter, a half, three quarters, full. */
export const GRIDLINE_FRACTIONS = [0, 0.25, 0.5, 0.75, 1];

const isTime = (v) => Number.isFinite(v) && v > 0;

/**
 * Bar heights as a percentage of the chart (0 to 100): seconds / capacity. A bar with no time has height 0 (and is not
 * drawn). A bar can never be taller than the chart: more than the capacity is cut to 100.
 */
export function barHeights(values, capacitySeconds) {
  return values.map((v) => (isTime(v) ? Math.min(100, (v / capacitySeconds) * 100) : 0));
}

/** The gridlines of a chart: for each fraction, its place (0 to 1), the time it stands for and the label for that time. */
export function gridlines(capacitySeconds) {
  return GRIDLINE_FRACTIONS.map((fraction) => {
    const seconds = fraction * capacitySeconds;
    return { fraction, seconds, label: formatDurationShort(seconds) };
  });
}

/**
 * The donut: each part's share of the time on the cards. The whole numbers for the legend always add up to 100
 * (the largest remainders get the leftover points). With no time at all every share is 0 and nothing divides by zero.
 */
export function donutShares(cards) {
  const total = cards.reduce((sum, c) => sum + (c.seconds > 0 ? c.seconds : 0), 0);
  if (!(total > 0)) {
    return { total: 0, parts: cards.map((c) => ({ key: c.key, name: c.name, icon: c.icon, seconds: 0, share: 0, percent: 0 })) };
  }
  const parts = cards.map((c) => {
    const seconds = c.seconds > 0 ? c.seconds : 0;
    return { key: c.key, name: c.name, icon: c.icon, seconds, share: seconds / total, percent: Math.floor((seconds / total) * 100) };
  });
  let leftover = 100 - parts.reduce((sum, p) => sum + p.percent, 0);
  const byRemainder = parts
    .map((p, index) => ({ index, remainder: p.share * 100 - p.percent }))
    .sort((a, b) => b.remainder - a.remainder || a.index - b.index);
  for (const { index } of byRemainder) {
    if (leftover <= 0) break;
    if (parts[index].seconds > 0) {
      parts[index].percent += 1;
      leftover -= 1;
    }
  }
  return { total, parts };
}

/** The CSS for the donut ring. The exact shares draw the ring; an empty ring is one neutral colour. */
export function conicGradient(parts, colors = DONUT_COLORS) {
  const used = parts.filter((p) => p.share > 0);
  if (used.length === 0) return "conic-gradient(var(--line) 0 100%)";
  let from = 0;
  const stops = parts.map((p, i) => {
    const start = from;
    from += p.share * 100;
    return p.share > 0 ? `${colors[i % colors.length]} ${start}% ${from}%` : null;
  });
  return `conic-gradient(${stops.filter(Boolean).join(", ")})`;
}

/**
 * The comparison line: how this period differs from the other one. null (hidden) when the other period is missing or empty.
 * `direction` is "up", "down" or "same" (a difference that rounds to 0 minutes is "same").
 */
export function compareTotals(shownSeconds, otherSeconds) {
  if (!Number.isFinite(shownSeconds) || !Number.isFinite(otherSeconds) || !(otherSeconds > 0)) return null;
  const diff = shownSeconds - otherSeconds;
  if (Math.round(Math.abs(diff) / 60) === 0) return { direction: "same", diffSeconds: 0, text: "No change" };
  const direction = diff > 0 ? "up" : "down";
  const sign = direction === "up" ? "+" : "−";
  return { direction, diffSeconds: Math.abs(diff), text: `${sign}${formatDuration(Math.abs(diff))}` };
}

/**
 * How many days of an in-progress period have gone by, counting today (1 on its first day). null when it can not be told:
 * the period has no day list, or today is outside it (for example the clock of this page and the agent disagree).
 */
export function elapsedDays(report, today) {
  const n = daysBetween(report.firstDay, today) + 1;
  return Number.isInteger(n) && n >= 1 && n <= report.days.length ? n : null;
}

/**
 * Compares the shown period with the other one. Two whole periods are compared as they are, unless one of them is still
 * in progress: then the comparison is fair. Only the first M days of BOTH are compared, where M is the number of days
 * that have gone by in the period in progress (and no more than either period has days). The days come from the
 * per-day lists of both reports.
 *
 * Returns { comparison, days }. `comparison` is compareTotals() or null (hidden); `days` is M for a fair comparison,
 * or null when whole periods were compared (also when a fair comparison was wanted but the day lists or today were missing).
 */
export function comparePeriods(shown, other, today) {
  const whole = { comparison: compareTotals(shown.totalSeconds, other.totalSeconds), days: null };
  const running = [shown, other].find((report) => report.status === "InProgress");
  if (!running) return whole;

  const elapsed = elapsedDays(running, today);
  if (elapsed === null || other.days.length === 0 || shown.days.length === 0) return whole;

  const days = Math.min(elapsed, shown.days.length, other.days.length);
  const firstDays = (report) => report.days.slice(0, days).reduce((sum, d) => sum + (isTime(d.totalSeconds) ? d.totalSeconds : 0), 0);
  return { comparison: compareTotals(firstDays(shown), firstDays(other)), days };
}

const STATUS = {
  InProgress: { label: "In progress", tone: "live" },
  Completed: { label: "Completed", tone: "done" },
  Upcoming: { label: "Upcoming", tone: "soon" },
};

/** The badge for a report's status, or null for a word the screen does not know (the badge is then hidden). */
export function statusBadge(status) {
  return STATUS[status] ?? null;
}

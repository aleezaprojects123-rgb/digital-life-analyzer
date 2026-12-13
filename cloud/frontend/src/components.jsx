import { useId, useState } from "react";
import { activityLabel, barHeights, conicGradient, DONUT_COLORS, DOMAIN_TO_PLATFORM, gridlines, QUALIFYING_CARD_SECONDS, resolveQuickSites, statusBadge } from "./model.js";
import { countWord, formatDuration, formatDurationShort, formatMoment } from "./format.js";
import { PLATFORM_ICON_NAMES, platformIconUrl } from "./platformIcons.js";
import { parseItemUrl } from "./dataSource.js";

// ---- the three states every page can be in -------------------------------------------------------------------------

const ERROR_HINTS = {
  unreachable: "Please check the tray icon, then try again.",
  refused: "The app answered, but it is not sharing reports right now. Check that tracking is switched on, then try again.",
  failed: "The app reported a problem. Please try again in a moment.",
  malformed: "The app sent an answer this page could not read. Please try again.",
};

export function StateCard({ icon, title, children, role }) {
  return (
    <article className="card state-card" role={role}>
      <div className="state-art" aria-hidden="true">{icon}</div>
      <h3>{title}</h3>
      {children}
    </article>
  );
}

export function LoadingState() {
  return (
    <StateCard icon="◌" title="Loading your data…" role="status">
      <p>Fetching your latest data. This usually takes a moment.</p>
    </StateCard>
  );
}

export function ErrorState({ kind, onRetry }) {
  return (
    <StateCard icon="⌁" title="Can't reach the Digital Life Analyzer app on this PC" role="alert">
      <p>{ERROR_HINTS[kind] ?? ERROR_HINTS.failed}</p>
      <button type="button" className="retry" onClick={onRetry}>Try again</button>
    </StateCard>
  );
}

export function EmptyState() {
  return (
    <StateCard icon="▤" title="Nothing tracked yet">
      <p>Start using Digital Life Analyzer to see your time summaries here.</p>
    </StateCard>
  );
}

// ---- pieces of the screens ---------------------------------------------------------------------------------------------

export function PageHead({ eyebrow, title, note }) {
  return (
    <div className="page-head">
      <div>
        <div className="eyebrow">{eyebrow}</div>
        <h1>{title}</h1>
      </div>
      {note ? <div className="subtle">{note}</div> : null}
    </div>
  );
}

/**
 * The icon of a platform: its local file when there is one (src/assets/platform-icons/), otherwise the generic icon
 * (`fallback`). The name is always written next to it, so the picture is decoration: its alt text is empty. A file that
 * fails to load falls back to the generic icon too. "Other sites" has no file, so it always shows the generic icon.
 */
export function PlatformIcon({ platform, fallback, size = 20 }) {
  const url = platform ? platformIconUrl(platform) : undefined;
  return <IconImage key={url ?? "generic"} url={url} fallback={fallback} size={size} />;
}

function IconImage({ url, fallback, size }) {
  const [failed, setFailed] = useState(false);
  if (!url || failed) return <span className="platform-glyph">{fallback}</span>;
  return <img className="platform-img" src={url} alt="" width={size} height={size} draggable={false} onError={() => setFailed(true)} />;
}

export function PlatformCard({ card }) {
  return (
    <article className="card platform-card" data-platform={card.key}>
      <div className="platform-top">
        <span className="platform-icon" aria-hidden="true"><PlatformIcon platform={card.key} fallback={card.icon} size={20} /></span>
        <span className="platform-name">{card.name}</span>
      </div>
      <div className="platform-time">{formatDuration(card.seconds)}</div>
      <div className="platform-count">{card.detail}</div>
      {card.links ? <TopTitles card={card} /> : null}
    </article>
  );
}

/**
 * "Top videos / links" under a platform card: collapsed until the button is used. Every title comes from a web page, so it is
 * untrusted: it is only ever put on the screen as TEXT (never as HTML, never as a link), its direction is worked out from the
 * text itself (dir="auto") and CSS cuts a long one. The agent sends the rows already sorted and already limited to the top 10.
 * A card whose answer had no `links` (an older agent) has no such section at all.
 */
function TopTitles({ card }) {
  const [open, setOpen] = useState(false);
  const [showAll, setShowAll] = useState(false);
  const bodyId = useId();
  const { items, untitled, notListed } = card.links;
  const hasUntitled = untitled.items > 0 || untitled.visits > 0 || untitled.seconds > 0;

  const INITIAL_COUNT = 10;
  const hasExtraItems = items.length > INITIAL_COUNT;
  const visibleItems = showAll || !hasExtraItems ? items : items.slice(0, INITIAL_COUNT);
  const extraItems = items.slice(INITIAL_COUNT);
  const remainingCount = extraItems.length + (notListed.items || 0);
  const remainingSeconds = extraItems.reduce((acc, it) => acc + it.seconds, 0) + (notListed.seconds || 0);

  return (
    <div className="titles">
      <button type="button" className="titles-toggle" aria-expanded={open} aria-controls={bodyId} onClick={() => setOpen((o) => !o)}>
        <span className="titles-caret" aria-hidden="true">{open ? "▾" : "▸"}</span>
        Top videos / links{" "}<span className="sr-only">on {card.name}</span>
      </button>
      <div id={bodyId} className="titles-body" hidden={!open}>
        {card.key === "facebook" && !items.some((it) => it.url) ? (
          <p className="titles-empty">Titles aren't recorded for Facebook</p>
        ) : card.key === "instagram" && items.length === 0 ? (
          <>
            <p className="titles-empty">Titles aren't recorded for Instagram Reels</p>
            {hasUntitled ? (
              <p className="titles-more">Untitled ({countWord(untitled.items, "item")}) · {formatDurationShort(untitled.seconds)}</p>
            ) : null}
          </>
        ) : (
          <>
            {items.length === 0 ? (
              <p className="titles-empty">No titles recorded yet</p>
            ) : (
              <ul className="title-list">
                {visibleItems.map((item, i) => {
                  const safeUrl = item.url ? parseItemUrl(item.url) : null;
                  return (
                    <li key={`${i}|${item.activityType}|${item.title}`}>
                      <span className="title-text" dir="auto" title={item.title}>{item.title}</span>
                      {safeUrl ? (
                        <span className="title-url" dir="ltr">{safeUrl}</span>
                      ) : null}
                      <span className="title-meta">
                        {activityLabel(item.activityType)} · {formatDurationShort(item.seconds)} · {countWord(item.visits, "visit")}
                      </span>
                    </li>
                  );
                })}
              </ul>
            )}
            {hasExtraItems ? (
              !showAll ? (
                <button
                  type="button"
                  className="titles-more"
                  onClick={() => setShowAll(true)}
                >
                  and {remainingCount} more · {formatDurationShort(remainingSeconds)}
                </button>
              ) : (
                <>
                  {notListed.items > 0 ? (
                    <p className="titles-more">and {notListed.items} more · {formatDurationShort(notListed.seconds)}</p>
                  ) : null}
                  <button
                    type="button"
                    className="titles-more"
                    onClick={() => setShowAll(false)}
                  >
                    Show less
                  </button>
                </>
              )
            ) : notListed.items > 0 ? (
              <p className="titles-more">and {notListed.items} more · {formatDurationShort(notListed.seconds)}</p>
            ) : null}
            {hasUntitled ? (
              <p className="titles-more">Untitled ({countWord(untitled.items, "item")}) · {formatDurationShort(untitled.seconds)}</p>
            ) : null}
          </>
        )}
      </div>
    </div>
  );
}

function extractSiteUrls(site, links) {
  const candidates = [];

  if (typeof site.url === "string") candidates.push(site.url);
  if (Array.isArray(site.urls)) {
    for (const u of site.urls) {
      if (typeof u === "string") candidates.push(u);
    }
  }
  if (site.links) {
    const items = Array.isArray(site.links) ? site.links : site.links.items;
    if (Array.isArray(items)) {
      for (const item of items) {
        if (typeof item?.url === "string") candidates.push(item.url);
      }
    }
  }

  const allLinks = Array.isArray(links) ? links : null;
  if (allLinks && site.domain) {
    const d = site.domain.toLowerCase();
    const plat = site.platform || DOMAIN_TO_PLATFORM[d] || DOMAIN_TO_PLATFORM[d.replace(/^www\./, "")];
    const found = allLinks.find((l) => {
      const p = (l.platform || l.domain || l.name || "").toLowerCase();
      return p === d || p === d.replace(/^www\./, "") || d === p.replace(/^www\./, "") || (plat && p === plat);
    });
    if (found) {
      const items = Array.isArray(found.items) ? found.items : Array.isArray(found.links) ? found.links : [];
      for (const item of items) {
        if (typeof item?.url === "string") candidates.push(item.url);
      }
    }
  }

  const safe = [];
  for (const c of candidates) {
    const valid = parseItemUrl(c);
    if (valid && !safe.includes(valid)) {
      safe.push(valid);
    }
  }
  return safe;
}

/**
 * The sites of the period with usage under 5 minutes (strictly < 300 seconds), including websites and social media platforms.
 * Websites with usage >= 300 seconds are displayed as Main Website Cards and omitted here to prevent duplicates.
 * Safe URLs are displayed as plain text. Domains are untrusted text, shown as plain text only.
 */
export function SitesSection({ sites, links, platforms }) {
  const headingId = useId();
  const safeSites = sites ?? { sites: [], quickVisitSites: 0, quickVisitSeconds: 0 };
  const allPlatforms = platforms ?? safeSites.platforms ?? [];
  const quick = resolveQuickSites(safeSites, allPlatforms);

  const rawSites = Array.isArray(safeSites.sites) ? safeSites.sites : [];
  const trackedSites = rawSites.filter((s) => (s.seconds ?? s.totalSeconds ?? 0) > 0);
  const addedCount = quick.filter(
    (s) => s.platform && !rawSites.some((rs) => (rs.domain || rs.name || "").toLowerCase() === s.domain.toLowerCase())
  ).length;
  const addedSeconds = quick
    .filter((s) => s.platform && !rawSites.some((rs) => (rs.domain || rs.name || "").toLowerCase() === s.domain.toLowerCase()))
    .reduce((sum, s) => sum + (s.seconds ?? s.totalSeconds ?? 0), 0);

  const totalQuickSites = (safeSites.quickVisitSites ?? 0) + addedCount;
  const totalQuickSeconds = (safeSites.quickVisitSeconds ?? 0) + addedSeconds;

  const more = safeSites.notListed ?? { sites: 0, seconds: 0 };
  const nothing = trackedSites.length === 0 && quick.length === 0 && more.sites === 0 && !(more.seconds > 0) && totalQuickSites === 0;
  const allLinks = links ?? safeSites.links;

  return (
    <section className="card sites-card" aria-labelledby={headingId}>
      <h2 id={headingId}>Sites</h2>
      {nothing ? (
        <p className="titles-empty">No other sites tracked in this period</p>
      ) : (
        <div>
          <h3>Quick visits (under 5 minutes)</h3>
          {totalQuickSites > 0 ? (
            <p className="quick-total">{countWord(totalQuickSites, "site")} · {formatDurationShort(totalQuickSeconds)} in total</p>
          ) : null}
          {quick.length === 0 ? <p className="titles-empty">None in this period</p> : <SiteList sites={quick} links={allLinks} />}
          {more.sites > 0 ? (
            <p className="titles-more">and {more.sites} more · {formatDurationShort(more.seconds)}</p>
          ) : more.seconds > 0 ? (
            <p className="titles-more">Pages without a site name · {formatDurationShort(more.seconds)}</p>
          ) : null}
        </div>
      )}
      <p className="subtle sites-privacy">Titles and sites stay on this PC</p>
    </section>
  );
}

function SiteList({ sites, links }) {
  return (
    <div className="quick-visits-scroll">
      <ul className="site-list">
        {sites.map((site, i) => {
          const urls = extractSiteUrls(site, links);
          return (
            <li key={`${i}|${site.domain}`}>
              <div className="site-info">
                <span className="site-domain" dir="auto" title={site.domain}>{site.domain}</span>
                {urls.map((url, uIdx) => (
                  <span key={uIdx} className="title-url" dir="ltr">{url}</span>
                ))}
              </div>
              <span className="site-time">{formatDurationShort(site.seconds)}</span>
            </li>
          );
        })}
      </ul>
    </div>
  );
}

export function StatusBadge({ status }) {
  const badge = statusBadge(status);
  if (!badge) return null;
  return <span className={`status status-${badge.tone}`}>{badge.label}</span>;
}

/**
 * Bars on a fixed real-time scale: a full-height bar is `capacitySeconds` (24 hours for a day, 7 days for a week block),
 * whatever the data says, and a bar can not be taller than that. Gridlines with labels mark 0, a quarter, a half, three
 * quarters and the full capacity. A bar with no time is not drawn at all. Each drawn bar has its real time ABOVE it (never
 * inside it, so a very small bar is still readable). `bars` is [{ key, label, seconds, title }].
 */
export function BarChart({ bars, capacitySeconds }) {
  const heights = barHeights(bars.map((b) => b.seconds), capacitySeconds);
  const lines = gridlines(capacitySeconds);
  return (
    <div className="chart">
      <div className="axis" aria-hidden="true">
        {lines.map((line) => (
          <span className="axis-label" key={line.fraction} style={{ bottom: `${line.fraction * 100}%` }}>{line.label}</span>
        ))}
      </div>
      <div className="plot">
        <div className="gridlines" aria-hidden="true">
          {lines.map((line) => (
            <div className="gridline" key={line.fraction} style={{ bottom: `${line.fraction * 100}%` }} />
          ))}
        </div>
        <div className="bar-chart" role="list" style={{ "--bars": bars.length }}>
          {bars.map((bar, i) => (
            <div className="bar-col" role="listitem" key={bar.key} title={bar.title} aria-label={`${bar.label}: ${formatDuration(bar.seconds)}`}>
              <div className="bar-track">
                {heights[i] > 0 ? (
                  <>
                    <div className="bar-value" style={{ bottom: `calc(${heights[i]}% + 5px)` }}>{formatDurationShort(bar.seconds)}</div>
                    <div className="bar" style={{ height: `${heights[i]}%` }} />
                  </>
                ) : null}
              </div>
              <div className="bar-day">{bar.label}</div>
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}

/** The ring and its legend. `shares` comes from donutShares(). */
export function Donut({ shares, totalSeconds }) {
  return (
    <div className="donut-layout">
      <div className="donut" style={{ background: conicGradient(shares.parts) }} role="img" aria-label="Share of time per platform">
        <div className="donut-center">
          {formatDuration(totalSeconds)}
          <small>Total</small>
        </div>
      </div>
      <div className="legend">
        {shares.parts.map((part, i) => (
          <div className="legend-row" key={part.key}>
            <span className="swatch" style={{ background: DONUT_COLORS[i % DONUT_COLORS.length] }} />
            <span className="legend-icon" aria-hidden="true"><PlatformIcon platform={part.key} fallback={part.icon} size={16} /></span>
            <span className="legend-name">{part.name}</span>
            <strong>{part.percent}%</strong>
          </div>
        ))}
      </div>
    </div>
  );
}

export function Comparison({ comparison, label }) {
  const arrows = { up: "↗", down: "↘", same: "→" };
  return (
    <div className="comparison" data-direction={comparison.direction}>
      <span aria-hidden="true">{arrows[comparison.direction]}</span>
      {comparison.text} {label}
    </div>
  );
}

/**
 * Categorized desktop activity periods (Contract 4). Kept strictly separate from website visit totals and cards.
 * Process names and categories are untrusted text and rendered as plain text only.
 */
// What was off, and why. "Website recording" reasons leave the Windows app running; the others stop everything.
const GAP_WORDS = {
  stopped: ["Website recording", () => "stopped with an emailed code"],
  extension_silent: ["Website recording", (browser) => `the extension was not responding in ${browser}`],
  paused: ["Tracking", () => "paused from the tray icon"],
  app_quit: ["Tracking", () => "the app was quit from the tray icon"],
  app_stopped: ["Tracking", () => "the app stopped unexpectedly"],
};
const BROWSER_NAMES = { chrome: "Chrome", edge: "Edge" };

/** "Tracking was off from X to Y", newest first. Nothing is shown when there was no gap. */
export function TrackingGapsSection({ gaps }) {
  const headingId = useId();
  if (!gaps || gaps.length === 0) return null;
  return (
    <section className="card activity-card" aria-labelledby={headingId}>
      <h2 id={headingId}>Times tracking was off</h2>
      <ul className="gap-list">
        {[...gaps].reverse().map((gap) => {
          const [what, why] = GAP_WORDS[gap.reason];
          return (
            <li key={`${gap.start}-${gap.reason}-${gap.browser}`}>
              <strong>
                {what} was off from {formatMoment(gap.start)} {gap.end === null ? "until now" : `to ${formatMoment(gap.end)}`}
              </strong>
              <span className="subtle"> · {why(BROWSER_NAMES[gap.browser] ?? "the browser")}</span>
            </li>
          );
        })}
      </ul>
    </section>
  );
}

export function ActivitySection({ activity }) {
  const [open, setOpen] = useState(false);
  const headingId = useId();
  const listId = useId();

  if (!activity || !(activity.periodCount > 0 || activity.totalSeconds > 0)) {
    return (
      <section className="card activity-card" aria-labelledby={headingId}>
        <h2 id={headingId}>Activity periods</h2>
        <p className="subtle activity-note">No desktop activity has been recorded for this period.</p>
      </section>
    );
  }

  const categories = Array.isArray(activity.categories) ? activity.categories : [];
  const periods = Array.isArray(activity.periods) ? activity.periods : [];
  const maxCatSeconds = Math.max(1, ...categories.map((c) => c.seconds || 0));

  return (
    <section className="card activity-card" aria-labelledby={headingId}>
      <div className="activity-head">
        <div>
          <h2 id={headingId}>Activity periods</h2>
          <p className="subtle activity-note">
            Categorized desktop activity is kept separate from website cards and visit totals.
          </p>
        </div>
        <div className="activity-totals">
          <strong>{formatDurationShort(activity.totalSeconds)}</strong>
          <span>{countWord(activity.periodCount, "period")}</span>
          {activity.excludedCount > 0 ? (
            <span className="activity-excluded">
              {countWord(activity.excludedCount, "excluded period")} · {formatDurationShort(activity.excludedSeconds)}
            </span>
          ) : null}
        </div>
      </div>

      {categories.length > 0 ? (
        <ul className="activity-categories">
          {categories.map((cat) => {
            const pct = Math.min(100, Math.round(((cat.seconds || 0) / maxCatSeconds) * 100));
            return (
              <li key={cat.category} className="activity-cat-row">
                <div className="activity-cat-top">
                  <span className="activity-cat-name">{cat.category}</span>
                  <span className="activity-cat-meta">
                    {formatDurationShort(cat.seconds)} · {countWord(cat.periodCount, "period")}
                  </span>
                </div>
                <div className="activity-cat-track" aria-hidden="true">
                  <div className="activity-cat-fill" style={{ width: `${pct}%` }} />
                </div>
              </li>
            );
          })}
        </ul>
      ) : null}

      {periods.length > 0 ? (
        <div className="activity-periods-wrap">
          <button
            type="button"
            className="titles-toggle"
            aria-expanded={open}
            aria-controls={listId}
            onClick={() => setOpen((v) => !v)}
          >
            <span className="titles-caret" aria-hidden="true">{open ? "▾" : "▸"}</span>
            Recent activity periods
          </button>
          <div id={listId} className="quick-visits-scroll" hidden={!open}>
            <ul className="site-list activity-period-list">
              {periods.map((p) => {
                const isExcluded = p.status === "excluded";
                const appLabel = isExcluded ? "Excluded app" : (p.appProcess || "Unknown app");
                return (
                  <li key={p.id}>
                    <div className="site-info">
                      <span className="site-domain">{p.category}</span>
                      <span className="title-meta">
                        {appLabel} · {p.status} · {p.evidenceState}
                      </span>
                    </div>
                    <span className="site-time">{formatDurationShort(p.durationSeconds)}</span>
                  </li>
                );
              })}
            </ul>
          </div>
        </div>
      ) : null}
    </section>
  );
}

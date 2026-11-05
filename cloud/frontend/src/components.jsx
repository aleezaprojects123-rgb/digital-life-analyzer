import { useId, useState } from "react";
import { activityLabel, barHeights, conicGradient, DONUT_COLORS, gridlines, statusBadge } from "./model.js";
import { countWord, formatDuration, formatDurationShort } from "./format.js";
import { PLATFORM_ICON_NAMES, platformIconUrl } from "./platformIcons.js";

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
  // Only the four platforms can have a file; anything else ("Other sites") always gets the generic icon.
  const url = PLATFORM_ICON_NAMES.includes(platform) ? platformIconUrl(platform) : undefined;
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
  const bodyId = useId();
  const { items, untitled, notListed } = card.links;
  const hasUntitled = untitled.items > 0 || untitled.visits > 0 || untitled.seconds > 0;

  return (
    <div className="titles">
      <button type="button" className="titles-toggle" aria-expanded={open} aria-controls={bodyId} onClick={() => setOpen((o) => !o)}>
        <span className="titles-caret" aria-hidden="true">{open ? "▾" : "▸"}</span>
        Top videos / links{" "}<span className="sr-only">on {card.name}</span>
      </button>
      <div id={bodyId} className="titles-body" hidden={!open}>
        {card.key === "facebook" ? (
          <p className="titles-empty">Titles aren't recorded for Facebook</p>
        ) : (
          <>
            {items.length === 0 ? (
              <p className="titles-empty">No titles recorded yet</p>
            ) : (
              <ul className="title-list">
                {items.map((item, i) => (
                  <li key={`${i}|${item.activityType}|${item.title}`}>
                    <span className="title-text" dir="auto" title={item.title}>{item.title}</span>
                    <span className="title-meta">
                      {activityLabel(item.activityType)} · {formatDurationShort(item.seconds)} · {countWord(item.visits, "visit")}
                    </span>
                  </li>
                ))}
              </ul>
            )}
            {notListed.items > 0 ? (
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

/**
 * The sites of the period that are not one of the four platforms, in two lists: the agent's own flag decides which list a site is
 * in (this code never works out the 5 minutes itself). The domains are untrusted text, shown as plain text only.
 */
export function SitesSection({ sites }) {
  const headingId = useId();
  const main = sites.sites.filter((s) => !s.quickVisit);
  const quick = sites.sites.filter((s) => s.quickVisit);
  const more = sites.notListed;
  const nothing = sites.sites.length === 0 && more.sites === 0 && !(more.seconds > 0);

  return (
    <section className="card sites-card" aria-labelledby={headingId}>
      <h2 id={headingId}>Sites</h2>
      {nothing ? (
        <p className="titles-empty">No other sites tracked in this period</p>
      ) : (
        <div className="sites-grid">
          <div>
            <h3>Main sites (5 minutes or more)</h3>
            {main.length === 0 ? <p className="titles-empty">None in this period</p> : <SiteList sites={main} />}
          </div>
          <div>
            <h3>Quick visits (under 5 minutes)</h3>
            {sites.quickVisitSites > 0 ? (
              <p className="quick-total">{countWord(sites.quickVisitSites, "site")} · {formatDurationShort(sites.quickVisitSeconds)} in total</p>
            ) : null}
            {quick.length === 0 ? <p className="titles-empty">None in this period</p> : <SiteList sites={quick} />}
            {more.sites > 0 ? (
              <p className="titles-more">and {more.sites} more · {formatDurationShort(more.seconds)}</p>
            ) : more.seconds > 0 ? (
              <p className="titles-more">Pages without a site name · {formatDurationShort(more.seconds)}</p>
            ) : null}
          </div>
        </div>
      )}
      <p className="subtle sites-privacy">Titles and sites stay on this PC</p>
    </section>
  );
}

function SiteList({ sites }) {
  return (
    <ul className="site-list">
      {sites.map((site, i) => (
        <li key={`${i}|${site.domain}`}>
          <span className="site-domain" dir="auto" title={site.domain}>{site.domain}</span>
          <span className="site-time">{formatDurationShort(site.seconds)}</span>
        </li>
      ))}
    </ul>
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

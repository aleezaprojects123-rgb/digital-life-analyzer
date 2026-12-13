import { ActivitySection, Donut, EmptyState, ErrorState, LoadingState, PageHead, PlatformCard, SitesSection, TrackingGapsSection } from "./components.jsx";
import { fetchToday } from "./dataSource.js";
import { formatDuration, formatLongDate } from "./format.js";
import { cardsFromToday, donutShares, highlightText, QUALIFYING_CARD_SECONDS } from "./model.js";
import { useAgentData } from "./useAgentData.js";

export default function TodayPage() {
  const [state, retry] = useAgentData(fetchToday);

  if (state.status !== "ready") {
    return (
      <section>
        <PageHead eyebrow="Your daily overview" title="Today" />
        {state.status === "loading" ? <LoadingState /> : <ErrorState kind={state.kind} onRetry={retry} />}
      </section>
    );
  }

  const today = state.data;
  const heading = formatLongDate(today.date) || "Today";
  const hasActivity = Boolean(today.activity && (today.activity.periodCount > 0 || today.activity.totalSeconds > 0));
  if (!(today.totalSeconds > 0) && !hasActivity) {
    return (
      <section>
        <PageHead eyebrow="Your daily overview" title={heading} />
        <EmptyState />
        <TrackingGapsSection gaps={today.trackingGaps} />
      </section>
    );
  }

  const cards = cardsFromToday(today);
  const highlight = highlightText(cards, today.totalSeconds);
  const shares = donutShares(cards);

  return (
    <section>
      <PageHead eyebrow="Your daily overview" title={heading} note="Times shown in hours and minutes" />
      <div className="grid summary-grid">
        <article className="card total-card">
          <div className="total-label">Total tracked time today</div>
          <div className="total-time">{formatDuration(today.totalSeconds)}</div>
        </article>
        {cards.map((card) => (
          <PlatformCard card={card} key={card.key} />
        ))}
      </div>
      {highlight ? (
        <div className="highlight">
          <span className="spark" aria-hidden="true">✦</span>
          <span>{highlight}</span>
        </div>
      ) : null}
      {today.sites || (today.platforms && today.platforms.some((p) => {
        const s = p.seconds ?? p.totalSeconds ?? 0;
        return s > 0 && s < QUALIFYING_CARD_SECONDS;
      })) ? (
        <SitesSection sites={today.sites} links={today.links} platforms={today.platforms} />
      ) : null}
      <ActivitySection activity={today.activity} />
      <TrackingGapsSection gaps={today.trackingGaps} />
      <div className="grid lower-grid">
        <article className="card chart-card">
          <h2>Today's time by platform</h2>
          <Donut shares={shares} totalSeconds={today.totalSeconds} />
        </article>
        <article className="card chart-card">
          <h2>A gentle note</h2>
          <p className="subtle">
            Your time is shown clearly, without scores or judgement. Use these summaries to understand your own patterns at your pace.
          </p>
          <div className="comparison note">
            <span aria-hidden="true">✦</span>Your activity, your choice.
          </div>
        </article>
      </div>
    </section>
  );
}

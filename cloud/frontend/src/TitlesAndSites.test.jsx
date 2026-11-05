// =====================================================================================================================
// TEST DATA. Every title, domain and number below is MADE UP for these tests. None of it is real activity, none of it is used by the app.
// These tests show the "Top videos / links" section under a platform card and the "Sites" section, as the screens build them from the
// agent's answer (already parsed by dataSource.js).
// =====================================================================================================================
import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { PlatformCard, SitesSection } from "./components.jsx";
import { activityLabel } from "./model.js";

afterEach(cleanup);

const remainder = (items = 0, seconds = 0, visits = 0) => ({ items, seconds, visits });

/** A card as cardsFromToday / cardsFromReport build it. */
const card = (key, links, over = {}) => ({
  key,
  name: { instagram: "Instagram", youtube: "YouTube", tiktok: "TikTok", facebook: "Facebook", other: "Other sites" }[key],
  icon: "▶",
  seconds: 3600,
  detail: "",
  content: {},
  ...(links ? { links } : {}),
  ...over,
});

const youtubeLinks = (over = {}) => ({
  platform: "youtube",
  items: [
    { title: "Slow Cooking For Beginners", activityType: "video", seconds: 750, visits: 2 },
    { title: "Tiny Clip", activityType: "short_video", seconds: 20, visits: 1 },
  ],
  untitled: remainder(3, 130, 3),
  notListed: remainder(2, 60, 2),
  ...over,
});

const button = () => screen.getByRole("button", { name: /Top videos \/ links/ });
const body = (container) => container.querySelector(".titles-body");

describe("Top videos / links under a platform card", () => {
  it("is collapsed by default: a button that says so, and the rows are not visible", () => {
    const { container } = render(<PlatformCard card={card("youtube", youtubeLinks())} />);
    expect(button()).toHaveAttribute("aria-expanded", "false");
    expect(body(container)).not.toBeVisible();
    expect(screen.getByText("Slow Cooking For Beginners")).not.toBeVisible();
  });

  it("is a real button, reachable with the keyboard, and it controls the section it opens", () => {
    const { container } = render(<PlatformCard card={card("youtube", youtubeLinks())} />);
    const toggle = button();
    expect(toggle.tagName).toBe("BUTTON");
    expect(toggle).toHaveAttribute("type", "button");
    expect(toggle).not.toHaveAttribute("tabindex", "-1");
    expect(toggle).not.toBeDisabled();
    expect(body(container)).toHaveAttribute("id", toggle.getAttribute("aria-controls"));
    expect(toggle).toHaveAccessibleName("Top videos / links on YouTube");
  });

  it("opens and closes with the button, and says so in aria-expanded", () => {
    const { container } = render(<PlatformCard card={card("youtube", youtubeLinks())} />);
    fireEvent.click(button());
    expect(button()).toHaveAttribute("aria-expanded", "true");
    expect(body(container)).toBeVisible();
    expect(screen.getByText("Slow Cooking For Beginners")).toBeVisible();

    fireEvent.click(button());
    expect(button()).toHaveAttribute("aria-expanded", "false");
    expect(body(container)).not.toBeVisible();
  });

  it("each row has the title, a short label for the kind, the time and the visits", () => {
    const { container } = render(<PlatformCard card={card("youtube", youtubeLinks())} />);
    fireEvent.click(button());
    const rows = [...container.querySelectorAll(".title-list li")];
    expect(rows).toHaveLength(2);
    expect(within(rows[0]).getByText("Slow Cooking For Beginners")).toBeInTheDocument();
    expect(rows[0].querySelector(".title-meta").textContent).toBe("Video · 13m · 2 visits"); // 750 s, in the short time format of the bar labels
    expect(rows[1].querySelector(".title-meta").textContent).toBe("Short · <1m · 1 visit");
  });

  it("the kind labels are short, and an unknown kind is just 'Item'", () => {
    expect([activityLabel("video"), activityLabel("short_video"), activityLabel("reel")]).toEqual(["Video", "Short", "Reel"]);
    for (const odd of ["", "<b>", "webpage", "constructor", "__proto__", undefined, null, 5]) expect(activityLabel(odd)).toBe("Item");
  });

  it("shows the untitled bucket as 'Untitled (N items)' with its time, and 'and N more' with the time of the rest", () => {
    const { container } = render(<PlatformCard card={card("youtube", youtubeLinks())} />);
    fireEvent.click(button());
    const text = body(container).textContent;
    expect(text).toContain("and 2 more · 1m");
    expect(text).toContain("Untitled (3 items) · 2m");
  });

  it("'Untitled (1 item)' is singular, and nothing is said about untitled or more when there is none", () => {
    const { container, rerender } = render(<PlatformCard card={card("youtube", youtubeLinks({ untitled: remainder(1, 60, 1), notListed: remainder() }))} />);
    fireEvent.click(button());
    expect(body(container).textContent).toContain("Untitled (1 item) · 1m");
    expect(body(container).textContent).not.toContain("more");

    rerender(<PlatformCard card={card("youtube", youtubeLinks({ untitled: remainder(), notListed: remainder() }))} />);
    expect(body(container).textContent).not.toContain("Untitled");
    expect(body(container).textContent).not.toContain("more");
  });

  it("a platform with no items says 'No titles recorded yet'", () => {
    const { container } = render(<PlatformCard card={card("tiktok", { platform: "tiktok", items: [], untitled: remainder(), notListed: remainder() })} />);
    fireEvent.click(button());
    expect(within(body(container)).getByText("No titles recorded yet")).toBeVisible();
    expect(container.querySelector(".title-list")).toBeNull();
  });

  it("with no items but untitled time, it says both", () => {
    const { container } = render(<PlatformCard card={card("instagram", { platform: "instagram", items: [], untitled: remainder(4, 300, 4), notListed: remainder() })} />);
    fireEvent.click(button());
    expect(body(container).textContent).toContain("No titles recorded yet");
    expect(body(container).textContent).toContain("Untitled (4 items) · 5m");
  });

  it("Facebook says that titles are not recorded, even if the agent sent something", () => {
    const { container } = render(<PlatformCard card={card("facebook", { platform: "facebook", items: [{ title: "Should Not Show", activityType: "reel", seconds: 5, visits: 1 }], untitled: remainder(4, 300, 4), notListed: remainder() })} />);
    fireEvent.click(button());
    expect(within(body(container)).getByText("Titles aren't recorded for Facebook")).toBeVisible();
    expect(body(container).textContent).not.toContain("Should Not Show");
    expect(body(container).textContent).not.toContain("No titles recorded yet");
  });

  it("a card without the agent's lists (an older agent) and the 'Other sites' card have no such section", () => {
    const { container, rerender } = render(<PlatformCard card={card("youtube", null)} />);
    expect(screen.queryByRole("button")).toBeNull();
    expect(container.querySelector(".titles")).toBeNull();
    rerender(<PlatformCard card={card("other", null)} />);
    expect(screen.queryByRole("button")).toBeNull();
  });

  it("titles are untrusted: markup in one is shown as text, nothing runs, nothing becomes a link or a picture", () => {
    const alert = vi.fn();
    vi.stubGlobal("alert", alert);
    const links = youtubeLinks({
      items: [
        { title: "<script>alert(1)</script>", activityType: "video", seconds: 5, visits: 1 },
        { title: "<img src=x onerror=alert(1)>", activityType: "video", seconds: 4, visits: 1 },
        { title: '<a href="https://evil.example/">click</a>', activityType: "video", seconds: 3, visits: 1 },
      ],
    });
    const { container } = render(<PlatformCard card={card("youtube", links)} />);
    fireEvent.click(button());
    const region = body(container);

    expect(region.textContent).toContain("<script>alert(1)</script>");
    expect(region.textContent).toContain("<img src=x onerror=alert(1)>");
    expect(region.textContent).toContain('<a href="https://evil.example/">click</a>');
    expect(region.querySelector("script, img, a, iframe, svg, [onerror], [href], [src]")).toBeNull();
    expect(alert).not.toHaveBeenCalled();
    vi.unstubAllGlobals();
  });

  it("every title has dir='auto', the full text in its tooltip, and is cut by CSS (not by the code)", () => {
    const long = "A very long title ".repeat(30).trim();
    const { container } = render(<PlatformCard card={card("youtube", youtubeLinks({ items: [{ title: long, activityType: "video", seconds: 5, visits: 1 }] }))} />);
    fireEvent.click(button());
    const text = container.querySelector(".title-text");
    expect(text).toHaveAttribute("dir", "auto");
    expect(text).toHaveAttribute("title", long);
    expect(text.textContent).toBe(long);
    expect(text).toHaveClass("title-text");
  });

  it("each card keeps its own open or closed state", () => {
    render(
      <>
        <PlatformCard card={card("youtube", youtubeLinks())} />
        <PlatformCard card={card("instagram", { platform: "instagram", items: [], untitled: remainder(), notListed: remainder() })} />
      </>,
    );
    const [first, second] = screen.getAllByRole("button", { name: /Top videos/ });
    fireEvent.click(first);
    expect(first).toHaveAttribute("aria-expanded", "true");
    expect(second).toHaveAttribute("aria-expanded", "false");
  });
});

// ---- Sites ------------------------------------------------------------------------------------------------------------------------

const site = (domain, seconds, quickVisit) => ({ domain, seconds, quickVisit });
const sites = (over = {}) => ({
  sites: [site("docs.example.org", 4200, false), site("news.example.org", 360, false), site("quick.example.org", 120, true), site("tiny.example.org", 20, true)],
  notListed: { sites: 0, seconds: 0 },
  quickVisitSites: 2,
  quickVisitSeconds: 150,
  ...over,
});
const column = (name) => screen.getByRole("heading", { name }).parentElement;

describe("the Sites section", () => {
  it("has a main list and a quick-visit list, a quick-visit total, and the privacy line", () => {
    render(<SitesSection sites={sites()} />);
    expect(screen.getByRole("heading", { name: "Sites", level: 2 })).toBeInTheDocument();
    const main = column("Main sites (5 minutes or more)");
    const quick = column("Quick visits (under 5 minutes)");
    expect(within(main).getAllByRole("listitem").map((li) => li.textContent)).toEqual(["docs.example.org1h 10m", "news.example.org6m"]);
    expect(within(quick).getAllByRole("listitem").map((li) => li.textContent)).toEqual(["quick.example.org2m", "tiny.example.org<1m"]);
    expect(within(quick).getByText("2 sites · 3m in total")).toBeInTheDocument();
    expect(screen.getByText("Titles and sites stay on this PC")).toBeInTheDocument();
  });

  it("the agent's quickVisit flag decides the list, not the time: nothing is worked out here", () => {
    // made up to disagree with any threshold: 100 s is flagged 'not quick', 5000 s is flagged 'quick'
    render(<SitesSection sites={sites({ sites: [site("flagged-main.example.org", 100, false), site("flagged-quick.example.org", 5000, true)], quickVisitSites: 1, quickVisitSeconds: 5000 })} />);
    expect(within(column("Main sites (5 minutes or more)")).getByText("flagged-main.example.org")).toBeInTheDocument();
    expect(within(column("Quick visits (under 5 minutes)")).getByText("flagged-quick.example.org")).toBeInTheDocument();
    expect(within(column("Main sites (5 minutes or more)")).queryByText("flagged-quick.example.org")).toBeNull();
    expect(within(column("Quick visits (under 5 minutes)")).queryByText("flagged-main.example.org")).toBeNull();
  });

  it("the quick-visit total is the agent's total (it counts sites the list left out), not a sum of what is listed", () => {
    render(<SitesSection sites={sites({ quickVisitSites: 40, quickVisitSeconds: 7200, notListed: { sites: 38, seconds: 7000 } })} />);
    const quick = column("Quick visits (under 5 minutes)");
    expect(within(quick).getByText("40 sites · 2h 00m in total")).toBeInTheDocument();
    expect(within(quick).getByText("and 38 more · 1h 57m")).toBeInTheDocument();
  });

  it("'1 site' is singular and there is no total line when nothing was a quick visit", () => {
    const { rerender } = render(<SitesSection sites={sites({ quickVisitSites: 1, quickVisitSeconds: 60 })} />);
    expect(screen.getByText("1 site · 1m in total")).toBeInTheDocument();
    rerender(<SitesSection sites={sites({ sites: [site("only-main.example.org", 900, false)], quickVisitSites: 0, quickVisitSeconds: 0 })} />);
    expect(screen.queryByText(/in total/)).toBeNull();
    expect(within(column("Quick visits (under 5 minutes)")).getByText("None in this period")).toBeInTheDocument();
  });

  it("time on pages with no site name is not lost", () => {
    render(<SitesSection sites={sites({ sites: [site("a.example.org", 600, false)], quickVisitSites: 0, quickVisitSeconds: 0, notListed: { sites: 0, seconds: 90 } })} />);
    expect(screen.getByText("Pages without a site name · 2m")).toBeInTheDocument();
  });

  it("says so when there are no sites at all, and still has the privacy line", () => {
    render(<SitesSection sites={sites({ sites: [], quickVisitSites: 0, quickVisitSeconds: 0 })} />);
    expect(screen.getByText("No other sites tracked in this period")).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: /Main sites/ })).toBeNull();
    expect(screen.getByText("Titles and sites stay on this PC")).toBeInTheDocument();
  });

  it("domains are untrusted: markup is shown as text, nothing becomes a link, and every domain has dir='auto'", () => {
    const alert = vi.fn();
    vi.stubGlobal("alert", alert);
    const bad = "<img src=x onerror=alert(1)>.example.org";
    const { container } = render(<SitesSection sites={sites({ sites: [site(bad, 900, false), site("<script>alert(2)</script>", 5, true)], quickVisitSites: 1, quickVisitSeconds: 5 })} />);

    expect(container.textContent).toContain(bad);
    expect(container.textContent).toContain("<script>alert(2)</script>");
    expect(container.querySelector("script, img, a, iframe, svg, [onerror], [href], [src]")).toBeNull();
    const domains = [...container.querySelectorAll(".site-domain")];
    expect(domains).toHaveLength(2);
    for (const d of domains) expect(d).toHaveAttribute("dir", "auto");
    expect(domains[0]).toHaveAttribute("title", bad);
    expect(alert).not.toHaveBeenCalled();
    vi.unstubAllGlobals();
  });
});

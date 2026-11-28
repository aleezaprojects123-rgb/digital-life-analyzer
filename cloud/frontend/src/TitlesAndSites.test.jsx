// =====================================================================================================================
// TEST DATA. Every title, domain and number below is MADE UP for these tests. None of it is real activity, none of it is used by the app.
// These tests show the "Top videos / links" section under a platform card and the "Sites" section, as the screens build them from the
// agent's answer (already parsed by dataSource.js).
// =====================================================================================================================
import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { PlatformCard, SitesSection } from "./components.jsx";
import { activityLabel, cardsFromToday, resolveQuickSites } from "./model.js";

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
    const { container } = render(<PlatformCard card={card("tiktok", { platform: "tiktok", items: [], untitled: remainder(4, 300, 4), notListed: remainder() })} />);
    fireEvent.click(button());
    expect(body(container).textContent).toContain("No titles recorded yet");
    expect(body(container).textContent).toContain("Untitled (4 items) · 5m");
  });

  it("Instagram says that reel titles are not recorded, and shows untitled time", () => {
    const { container } = render(<PlatformCard card={card("instagram", { platform: "instagram", items: [], untitled: remainder(52, 5000, 52), notListed: remainder() })} />);
    fireEvent.click(button());
    expect(within(body(container)).getByText("Titles aren't recorded for Instagram Reels")).toBeVisible();
    expect(body(container).textContent).not.toContain("No titles recorded yet");
    expect(body(container).textContent).toContain("Untitled (52 items) · 1h 23m");
  });

  it("Facebook says that titles are not recorded, even if the agent sent something", () => {
    const { container } = render(<PlatformCard card={card("facebook", { platform: "facebook", items: [{ title: "Should Not Show", activityType: "reel", seconds: 5, visits: 1 }], untitled: remainder(4, 300, 4), notListed: remainder() })} />);
    fireEvent.click(button());
    expect(within(body(container)).getByText("Titles aren't recorded for Facebook")).toBeVisible();
    expect(body(container).textContent).not.toContain("Should Not Show");
    expect(body(container).textContent).not.toContain("No titles recorded yet");
  });

  it("Facebook renders safe URLs as plain text when items have URLs", () => {
    const { container } = render(
      <PlatformCard
        card={card("facebook", {
          platform: "facebook",
          items: [{ title: "Reel 12345", url: "https://www.facebook.com/reel/123456789012345", activityType: "reel", seconds: 60, visits: 1 }],
          untitled: remainder(),
          notListed: remainder(),
        })}
      />
    );
    fireEvent.click(button());
    expect(within(body(container)).getByText("https://www.facebook.com/reel/123456789012345")).toBeVisible();
    expect(within(body(container)).getByText("Reel 12345")).toBeVisible();
    expect(container.querySelector("a")).toBeNull();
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

  it("expands 'and X more' when clicked to reveal all remaining recorded links, and collapses back", () => {
    const seventeenItems = Array.from({ length: 17 }, (_, i) => ({
      title: `Video Title ${i + 1}`,
      activityType: "video",
      seconds: (18 - i) * 10,
      visits: 1,
    }));
    const { container } = render(
      <PlatformCard
        card={card("youtube", {
          platform: "youtube",
          items: seventeenItems,
          untitled: remainder(),
          notListed: remainder(),
        })}
      />,
    );
    fireEvent.click(button());

    // Initially in compact view: exactly 10 items shown
    let rows = container.querySelectorAll(".title-list li");
    expect(rows).toHaveLength(10);
    expect(within(body(container)).getByText("Video Title 1")).toBeVisible();
    expect(within(body(container)).getByText("Video Title 10")).toBeVisible();
    expect(within(body(container)).queryByText("Video Title 11")).toBeNull();

    // "and 7 more" button is present and clickable
    const moreBtn = screen.getByRole("button", { name: /^and 7 more/ });
    expect(moreBtn).toBeVisible();

    // Click "and 7 more" to expand
    fireEvent.click(moreBtn);

    // All 17 items are now revealed
    rows = container.querySelectorAll(".title-list li");
    expect(rows).toHaveLength(17);
    expect(within(body(container)).getByText("Video Title 11")).toBeVisible();
    expect(within(body(container)).getByText("Video Title 17")).toBeVisible();

    // "Show less" button is present
    const lessBtn = screen.getByRole("button", { name: "Show less" });
    expect(lessBtn).toBeVisible();

    // Click "Show less" to collapse back
    fireEvent.click(lessBtn);
    rows = container.querySelectorAll(".title-list li");
    expect(rows).toHaveLength(10);
    expect(within(body(container)).queryByText("Video Title 11")).toBeNull();
    expect(screen.getByRole("button", { name: /^and 7 more/ })).toBeVisible();
  });

  it("website cards (ChatGPT, W3Schools) display their recorded links using the standard card design", () => {
    const chatGptCard = {
      key: "chatgpt.com",
      name: "ChatGPT",
      icon: "🌐",
      seconds: 1200,
      detail: "",
      content: {},
      links: {
        platform: "chatgpt.com",
        items: [
          { title: "React State Management Discussion", activityType: "webpage", seconds: 800, visits: 3 },
          { title: "Python Async Architecture", activityType: "webpage", seconds: 400, visits: 2 },
        ],
        untitled: remainder(),
        notListed: remainder(),
      },
    };
    const { container } = render(<PlatformCard card={chatGptCard} />);
    const toggle = screen.getByRole("button", { name: /Top videos \/ links on ChatGPT/ });
    expect(toggle).toBeVisible();
    fireEvent.click(toggle);

    const rows = container.querySelectorAll(".title-list li");
    expect(rows).toHaveLength(2);
    expect(within(body(container)).getByText("React State Management Discussion")).toBeVisible();
    expect(within(body(container)).getByText("Python Async Architecture")).toBeVisible();
    expect(rows[0].querySelector(".title-meta").textContent).toContain("Item · 13m · 3 visits");
  });

  it("renders a safe URL as plain text below the title (no anchor, no href)", () => {
    const customCard = {
      key: "w3schools.com",
      name: "W3Schools",
      icon: "🌐",
      seconds: 600,
      detail: "",
      content: {},
      links: {
        platform: "w3schools.com",
        items: [
          { title: "JavaScript Tutorial", activityType: "webpage", seconds: 400, visits: 2, url: "https://www.w3schools.com/js/default.asp" },
          { title: "HTML Tutorial", activityType: "webpage", seconds: 200, visits: 1 },
        ],
        untitled: remainder(),
        notListed: remainder(),
      },
    };
    const { container } = render(<PlatformCard card={customCard} />);
    fireEvent.click(button());

    const rows = container.querySelectorAll(".title-list li");
    expect(rows).toHaveLength(2);

    // Row 0 has a safe URL -> rendered as plain text span, NOT as <a>
    expect(rows[0].querySelector("a")).toBeNull();
    const titleSpan = rows[0].querySelector("span.title-text");
    expect(titleSpan).not.toBeNull();
    expect(titleSpan.tagName).toBe("SPAN");
    expect(titleSpan.textContent).toBe("JavaScript Tutorial");
    const urlSpan = rows[0].querySelector("span.title-url");
    expect(urlSpan).not.toBeNull();
    expect(urlSpan.textContent).toBe("https://www.w3schools.com/js/default.asp");

    // Row 1 has no URL -> only title span, no url span
    expect(rows[1].querySelector("a")).toBeNull();
    const spanEl = rows[1].querySelector("span.title-text");
    expect(spanEl).not.toBeNull();
    expect(spanEl.textContent).toBe("HTML Tutorial");
    expect(rows[1].querySelector("span.title-url")).toBeNull();
  });

  it("defensively suppresses non-http or masked URLs at render time", () => {
    const cardWithBadUrls = {
      key: "docs.example.org",
      name: "Docs",
      icon: "🌐",
      seconds: 500,
      detail: "",
      content: {},
      links: {
        platform: "docs.example.org",
        items: [
          { title: "XSS Attempt", activityType: "webpage", seconds: 300, visits: 1, url: "javascript:alert(1)" },
          { title: "Masked URL", activityType: "webpage", seconds: 200, visits: 1, url: "https://docs.example.org/doc/*" },
        ],
        untitled: remainder(),
        notListed: remainder(),
      },
    };
    const { container } = render(<PlatformCard card={cardWithBadUrls} />);
    fireEvent.click(button());

    const rows = container.querySelectorAll(".title-list li");
    expect(rows[0].querySelector("a")).toBeNull();
    expect(rows[0].querySelector("span.title-text").textContent).toBe("XSS Attempt");
    expect(rows[0].querySelector("span.title-url")).toBeNull();
    expect(rows[1].querySelector("a")).toBeNull();
    expect(rows[1].querySelector("span.title-text").textContent).toBe("Masked URL");
    expect(rows[1].querySelector("span.title-url")).toBeNull();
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
  it("shows only Quick visits (omits main sites to avoid duplicating cards), a quick-visit total, and the privacy line", () => {
    render(<SitesSection sites={sites()} />);
    expect(screen.getByRole("heading", { name: "Sites", level: 2 })).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: /Main sites/ })).toBeNull();
    expect(screen.queryByText("docs.example.org")).toBeNull();
    expect(screen.queryByText("news.example.org")).toBeNull();
    const quick = column("Quick visits (under 5 minutes)");
    expect(within(quick).getAllByRole("listitem").map((li) => li.textContent)).toEqual(["quick.example.org2m", "tiny.example.org<1m"]);
    expect(within(quick).getByText("2 sites · 3m in total")).toBeInTheDocument();
    expect(screen.getByText("Titles and sites stay on this PC")).toBeInTheDocument();
  });

  it("the agent's quickVisit flag decides whether a site is in Quick visits", () => {
    // made up to disagree with any threshold: 100 s is flagged 'not quick', 5000 s is flagged 'quick'
    render(<SitesSection sites={sites({ sites: [site("flagged-main.example.org", 100, false), site("flagged-quick.example.org", 5000, true)], quickVisitSites: 1, quickVisitSeconds: 5000 })} />);
    expect(within(column("Quick visits (under 5 minutes)")).getByText("flagged-quick.example.org")).toBeInTheDocument();
    expect(within(column("Quick visits (under 5 minutes)")).queryByText("flagged-main.example.org")).toBeNull();
  });

  it("fallback classification when quickVisit is undefined uses strictly < 300s (299s = Quick, 300s/301s omitted from Quick)", () => {
    render(<SitesSection sites={sites({
      sites: [
        { domain: "under.example.org", seconds: 299 },
        { domain: "exact.example.org", seconds: 300 },
        { domain: "over.example.org", seconds: 301 },
      ],
      quickVisitSites: 1,
      quickVisitSeconds: 299,
    })} />);
    const quick = column("Quick visits (under 5 minutes)");
    expect(within(quick).getByText("under.example.org")).toBeInTheDocument();
    expect(within(quick).queryByText("exact.example.org")).toBeNull();
    expect(within(quick).queryByText("over.example.org")).toBeNull();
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
    const { container } = render(<SitesSection sites={sites({ sites: [site(bad, 200, true), site("<script>alert(2)</script>", 5, true)], quickVisitSites: 2, quickVisitSeconds: 205 })} />);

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

  describe("Quick visits safe URL display (Fix 4)", () => {
    it("displays a single safe URL as plain text under the correct website (no anchor, no href)", () => {
      const testSites = {
        sites: [
          {
            domain: "quick.example.org",
            seconds: 120,
            quickVisit: true,
            url: "https://quick.example.org/article-1",
          },
        ],
        quickVisitSites: 1,
        quickVisitSeconds: 120,
      };
      const { container } = render(<SitesSection sites={testSites} />);
      const quick = column("Quick visits (under 5 minutes)");
      expect(within(quick).getByText("quick.example.org")).toBeInTheDocument();
      expect(within(quick).getByText("2m")).toBeInTheDocument();
      const urlSpan = within(quick).getByText("https://quick.example.org/article-1");
      expect(urlSpan).toBeInTheDocument();
      expect(urlSpan.tagName).toBe("SPAN");
      expect(urlSpan).toHaveClass("title-url");
      expect(container.querySelector("a")).toBeNull();
      expect(container.querySelector("[href]")).toBeNull();
    });

    it("displays multiple safe URLs for a website without mixing them with other websites", () => {
      const testSites = {
        sites: [
          {
            domain: "alpha.example.org",
            seconds: 180,
            quickVisit: true,
            urls: ["https://alpha.example.org/page-1", "https://alpha.example.org/page-2"],
          },
          {
            domain: "beta.example.org",
            seconds: 90,
            quickVisit: true,
            url: "https://beta.example.org/home",
          },
        ],
        quickVisitSites: 2,
        quickVisitSeconds: 270,
      };
      const { container } = render(<SitesSection sites={testSites} />);
      const quick = column("Quick visits (under 5 minutes)");
      const listItems = within(quick).getAllByRole("listitem");
      expect(listItems).toHaveLength(2);

      // alpha has its two URLs and not beta's
      expect(within(listItems[0]).getByText("alpha.example.org")).toBeInTheDocument();
      expect(within(listItems[0]).getByText("https://alpha.example.org/page-1")).toBeInTheDocument();
      expect(within(listItems[0]).getByText("https://alpha.example.org/page-2")).toBeInTheDocument();
      expect(within(listItems[0]).queryByText("https://beta.example.org/home")).toBeNull();

      // beta has its URL and not alpha's
      expect(within(listItems[1]).getByText("beta.example.org")).toBeInTheDocument();
      expect(within(listItems[1]).getByText("https://beta.example.org/home")).toBeInTheDocument();
      expect(within(listItems[1]).queryByText("https://alpha.example.org/page-1")).toBeNull();

      expect(container.querySelector("a")).toBeNull();
      expect(container.querySelector("[href]")).toBeNull();
    });

    it("extracts and associates safe URLs from the links prop (PlatformLinks) matching the domain", () => {
      const testSites = {
        sites: [
          { domain: "quick.example.org", seconds: 120, quickVisit: true },
        ],
        quickVisitSites: 1,
        quickVisitSeconds: 120,
      };
      const testLinks = [
        {
          platform: "quick.example.org",
          items: [
            { title: "Quick Page 1", url: "https://quick.example.org/doc", seconds: 60, visits: 1 },
            { title: "Quick Page 2", url: "https://quick.example.org/help", seconds: 60, visits: 1 },
          ],
        },
        {
          platform: "other.example.org",
          items: [
            { title: "Other Page", url: "https://other.example.org/unrelated", seconds: 300, visits: 1 },
          ],
        },
      ];
      const { container } = render(<SitesSection sites={testSites} links={testLinks} />);
      const quick = column("Quick visits (under 5 minutes)");
      expect(within(quick).getByText("https://quick.example.org/doc")).toBeInTheDocument();
      expect(within(quick).getByText("https://quick.example.org/help")).toBeInTheDocument();
      expect(within(quick).queryByText("https://other.example.org/unrelated")).toBeNull();
      expect(container.querySelector("a")).toBeNull();
      expect(container.querySelector("[href]")).toBeNull();
    });

    it("suppresses unsafe schemes (javascript:) and masked URLs containing *", () => {
      const testSites = {
        sites: [
          {
            domain: "unsafe.example.org",
            seconds: 60,
            quickVisit: true,
            urls: [
              "javascript:alert(1)",
              "https://unsafe.example.org/masked/*",
              "data:text/html,bad",
              "https://unsafe.example.org/safe-page",
            ],
          },
        ],
        quickVisitSites: 1,
        quickVisitSeconds: 60,
      };
      const { container } = render(<SitesSection sites={testSites} />);
      const quick = column("Quick visits (under 5 minutes)");
      expect(within(quick).getByText("unsafe.example.org")).toBeInTheDocument();
      expect(within(quick).getByText("https://unsafe.example.org/safe-page")).toBeInTheDocument();
      expect(within(quick).queryByText(/javascript/)).toBeNull();
      expect(within(quick).queryByText(/masked/)).toBeNull();
      expect(within(quick).queryByText(/data:/)).toBeNull();
      expect(container.querySelector("a")).toBeNull();
      expect(container.querySelector("[href]")).toBeNull();
    });

    it("displays website name and time correctly when no URL is available (does not invent homepages)", () => {
      const testSites = {
        sites: [
          { domain: "plain.example.org", seconds: 45, quickVisit: true },
        ],
        quickVisitSites: 1,
        quickVisitSeconds: 45,
      };
      const { container } = render(<SitesSection sites={testSites} />);
      const quick = column("Quick visits (under 5 minutes)");
      expect(within(quick).getByText("plain.example.org")).toBeInTheDocument();
      expect(within(quick).getByText("1m")).toBeInTheDocument();
      expect(within(quick).queryByText("http")).toBeNull();
      expect(container.querySelectorAll(".title-url")).toHaveLength(0);
      expect(container.querySelector("a")).toBeNull();
      expect(container.querySelector("[href]")).toBeNull();
    });
  });

  describe("Fix 5: Universal website tracking and display (no minimum visit duration)", () => {
    it("resolveQuickSites: correctly classifies 0s, 1s, 2s, 10s, 30s, 299s, 300s, 301s for platforms and websites", () => {
      const sitesData = {
        sites: [
          { domain: "zero.example.org", seconds: 0 },
          { domain: "one-sec.example.org", seconds: 1 },
          { domain: "ten-sec.example.org", seconds: 10 },
          { domain: "thirty-sec.example.org", seconds: 30 },
          { domain: "under299.example.org", seconds: 299 },
          { domain: "exact300.example.org", seconds: 300 },
          { domain: "over301.example.org", seconds: 301 },
        ],
      };
      const platformsData = [
        { platform: "youtube", seconds: 1 },
        { platform: "instagram", seconds: 2 },
        { platform: "tiktok", seconds: 29 },
        { platform: "facebook", seconds: 299 },
        { platform: "zero-plat", seconds: 0 },
        { platform: "main-plat", seconds: 300 },
      ];

      const quick = resolveQuickSites(sitesData, platformsData);

      // 0s and >= 300s excluded
      expect(quick.some((s) => s.domain === "zero.example.org")).toBe(false);
      expect(quick.some((s) => s.domain === "exact300.example.org")).toBe(false);
      expect(quick.some((s) => s.domain === "over301.example.org")).toBe(false);
      expect(quick.some((s) => s.platform === "zero-plat")).toBe(false);
      expect(quick.some((s) => s.platform === "main-plat")).toBe(false);

      // 1s, 2s, 10s, 29s, 30s, 299s included
      expect(quick.some((s) => s.domain === "one-sec.example.org" && s.seconds === 1)).toBe(true);
      expect(quick.some((s) => s.domain === "ten-sec.example.org" && s.seconds === 10)).toBe(true);
      expect(quick.some((s) => s.domain === "thirty-sec.example.org" && s.seconds === 30)).toBe(true);
      expect(quick.some((s) => s.domain === "under299.example.org" && s.seconds === 299)).toBe(true);
      expect(quick.some((s) => s.domain === "youtube.com" && s.seconds === 1)).toBe(true);
      expect(quick.some((s) => s.domain === "instagram.com" && s.seconds === 2)).toBe(true);
      expect(quick.some((s) => s.domain === "tiktok.com" && s.seconds === 29)).toBe(true);
      expect(quick.some((s) => s.domain === "facebook.com" && s.seconds === 299)).toBe(true);

      // Sorted descending by seconds
      for (let i = 0; i < quick.length - 1; i++) {
        expect(quick[i].seconds).toBeGreaterThanOrEqual(quick[i + 1].seconds);
      }
    });

    it("displays short visits (1s to 299s) to YouTube, Instagram, TikTok, and Facebook in Quick Visits", () => {
      const testSites = {
        sites: [],
        quickVisitSites: 0,
        quickVisitSeconds: 0,
      };
      const testPlatforms = [
        { platform: "youtube", seconds: 1 },
        { platform: "instagram", seconds: 45 },
        { platform: "tiktok", seconds: 12 },
        { platform: "facebook", seconds: 200 },
      ];
      const testLinks = [
        {
          platform: "youtube",
          items: [{ title: "Short YT Clip", url: "https://www.youtube.com/watch?v=short1", seconds: 1, visits: 1 }],
        },
        {
          platform: "instagram",
          items: [{ title: "Quick Reel", url: "https://www.instagram.com/reel/reel1", seconds: 45, visits: 1 }],
        },
        {
          platform: "tiktok",
          items: [{ title: "Quick Video", url: "https://www.tiktok.com/@user/video/tt1", seconds: 12, visits: 1 }],
        },
        {
          platform: "facebook",
          items: [{ title: "Reel", url: "https://www.facebook.com/watch/?v=fb1", seconds: 200, visits: 1 }],
        },
      ];

      const { container } = render(<SitesSection sites={testSites} links={testLinks} platforms={testPlatforms} />);
      const quick = column("Quick visits (under 5 minutes)");

      // All four platforms appear with their domains
      expect(within(quick).getByText("youtube.com")).toBeInTheDocument();
      expect(within(quick).getByText("instagram.com")).toBeInTheDocument();
      expect(within(quick).getByText("tiktok.com")).toBeInTheDocument();
      expect(within(quick).getByText("facebook.com")).toBeInTheDocument();

      // Safe URLs appear as plain text (with query params stripped by the privacy sanitizer)
      expect(within(quick).getByText("https://www.youtube.com/watch")).toBeInTheDocument();
      expect(within(quick).getByText("https://www.instagram.com/reel/reel1")).toBeInTheDocument();
      expect(within(quick).getByText("https://www.tiktok.com/@user/video/tt1")).toBeInTheDocument();
      expect(within(quick).getByText("https://www.facebook.com/watch/")).toBeInTheDocument();

      // Total count reflects all 4 platforms
      expect(within(quick).getByText(/4 sites/)).toBeInTheDocument();

      // Non-clickable: no <a> or href attributes
      expect(container.querySelector("a")).toBeNull();
      expect(container.querySelector("[href]")).toBeNull();
    });

    it("ordinary websites (Wikipedia, W3Schools) follow the universal rule and appear in Quick Visits for short visits", () => {
      const testSites = {
        sites: [
          { domain: "wikipedia.org", seconds: 1 },
          { domain: "w3schools.com", seconds: 10 },
        ],
        quickVisitSites: 2,
        quickVisitSeconds: 11,
      };
      const testLinks = [
        {
          platform: "wikipedia.org",
          items: [{ title: "Main Page", url: "https://en.wikipedia.org/wiki/Main_Page", seconds: 1, visits: 1 }],
        },
        {
          platform: "w3schools.com",
          items: [{ title: "HTML Intro", url: "https://www.w3schools.com/html/default.asp", seconds: 10, visits: 1 }],
        },
      ];

      const { container } = render(<SitesSection sites={testSites} links={testLinks} />);
      const quick = column("Quick visits (under 5 minutes)");

      expect(within(quick).getByText("wikipedia.org")).toBeInTheDocument();
      expect(within(quick).getByText("w3schools.com")).toBeInTheDocument();
      expect(within(quick).getByText("https://en.wikipedia.org/wiki/Main_Page")).toBeInTheDocument();
      expect(within(quick).getByText("https://www.w3schools.com/html/default.asp")).toBeInTheDocument();
      expect(container.querySelector("a")).toBeNull();
      expect(container.querySelector("[href]")).toBeNull();
    });

    it("does not duplicate platforms or websites between Main Cards (>= 300s) and Quick Visits (< 300s)", () => {
      const todayData = {
        date: "2026-10-31",
        totalSeconds: 3600,
        platforms: [
          { platform: "youtube", seconds: 300, content: { videos: 1 } },
          { platform: "instagram", seconds: 299, content: { reels: 1 } },
        ],
        sites: {
          sites: [
            { domain: "w3schools.com", seconds: 301, quickVisit: false },
            { domain: "wikipedia.org", seconds: 2, quickVisit: true },
          ],
          quickVisitSites: 1,
          quickVisitSeconds: 2,
        },
      };

      const cards = cardsFromToday(todayData);
      // Main cards should only contain >= 300s
      expect(cards.some((c) => c.key === "youtube")).toBe(true);
      expect(cards.some((c) => c.key === "w3schools.com")).toBe(true);
      expect(cards.some((c) => c.key === "instagram")).toBe(false);
      expect(cards.some((c) => c.key === "wikipedia.org")).toBe(false);

      const quick = resolveQuickSites(todayData.sites, todayData.platforms);
      // Quick visits should only contain < 300s
      expect(quick.some((s) => s.domain === "instagram.com")).toBe(true);
      expect(quick.some((s) => s.domain === "wikipedia.org")).toBe(true);
      expect(quick.some((s) => s.domain === "youtube.com")).toBe(false);
      expect(quick.some((s) => s.domain === "w3schools.com")).toBe(false);
    });

    it("deduplicates domain entries when both sites and platforms report the same domain", () => {
      const sitesData = {
        sites: [
          { domain: "youtube.com", seconds: 60, quickVisit: true },
        ],
        quickVisitSites: 1,
        quickVisitSeconds: 60,
      };
      const platformsData = [
        { platform: "youtube", seconds: 60 },
      ];

      const quick = resolveQuickSites(sitesData, platformsData);
      expect(quick.filter((s) => s.domain === "youtube.com")).toHaveLength(1);
    });

    it("displays empty state when all platform and website visits are 0 seconds or empty", () => {
      const testSites = {
        sites: [{ domain: "idle.example.org", seconds: 0 }],
        quickVisitSites: 0,
        quickVisitSeconds: 0,
      };
      const testPlatforms = [
        { platform: "youtube", seconds: 0 },
        { platform: "instagram", seconds: 0 },
      ];

      render(<SitesSection sites={testSites} platforms={testPlatforms} />);
      expect(screen.getByText("No other sites tracked in this period")).toBeInTheDocument();
      expect(screen.queryByRole("heading", { name: "Quick visits (under 5 minutes)" })).toBeNull();
    });

    it("renders a dedicated vertical scroll container around Quick Visits entries and retains every entry for large lists (50+ sites)", () => {
      const largeSiteList = Array.from({ length: 55 }, (_, i) => ({
        domain: `site-${i + 1}.example.org`,
        seconds: 60,
        quickVisit: true,
      }));
      const testSites = {
        sites: largeSiteList,
        quickVisitSites: 55,
        quickVisitSeconds: 55 * 60,
      };

      const { container } = render(<SitesSection sites={testSites} />);
      const quick = column("Quick visits (under 5 minutes)");

      // Dedicated scroll container exists around the entries
      const scrollContainer = quick.querySelector(".quick-visits-scroll");
      expect(scrollContainer).toBeInTheDocument();

      const list = scrollContainer.querySelector("ul.site-list");
      expect(list).toBeInTheDocument();

      // All 55 entries are rendered without omission, pagination, or truncation
      const items = within(scrollContainer).getAllByRole("listitem");
      expect(items).toHaveLength(55);
      expect(within(scrollContainer).getByText("site-1.example.org")).toBeInTheDocument();
      expect(within(scrollContainer).getByText("site-55.example.org")).toBeInTheDocument();

      // Totals and header remain intact above the scroll container
      expect(within(quick).getByText("55 sites · 55m in total")).toBeInTheDocument();
      expect(container.querySelector("button.load-more")).toBeNull();
    });
  });
});

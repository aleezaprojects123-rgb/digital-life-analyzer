// TEST DATA. Everything below is made-up test data.
import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { TrackingGapsSection } from "./components.jsx";
import { parseToday } from "./dataSource.js";
import { formatMoment } from "./format.js";

afterEach(cleanup);

const answer = (trackingGaps) => ({ date: "2026-12-13", totalSeconds: 0, otherPlatformsSeconds: 0, platforms: [], trackingGaps });
const at = (h, m) => new Date(2026, 11, 13, h, m).toISOString(); // local time, so the text is the same in every time zone
const gap = (reason, extra = {}) => ({ start: at(14, 2), end: at(14, 30), reason, browser: null, ...extra });

describe("times tracking was off", () => {
  it("writes a moment as day, month and time on this PC's clock", () => {
    expect(formatMoment(new Date(2026, 11, 3, 9, 5).getTime())).toBe("3 Dec, 09:05");
  });

  it("says from when to when, what was off and why, newest first", () => {
    const parsed = parseToday(answer([gap("paused"), gap("stopped", { start: at(16, 0), end: at(16, 10), browser: "chrome" })]));
    render(<TrackingGapsSection gaps={parsed.trackingGaps} />);
    const rows = screen.getAllByRole("listitem").map((li) => li.textContent);
    expect(rows).toEqual([
      "Website recording was off from 13 Dec, 16:00 to 13 Dec, 16:10 · stopped with an emailed code",
      "Tracking was off from 13 Dec, 14:02 to 13 Dec, 14:30 · paused from the tray icon",
    ]);
  });

  it("says a gap that is still open lasts until now, and names the silent browser", () => {
    const parsed = parseToday(answer([gap("extension_silent", { end: null, browser: "edge" })]));
    render(<TrackingGapsSection gaps={parsed.trackingGaps} />);
    expect(screen.getByRole("listitem").textContent).toBe(
      "Website recording was off from 13 Dec, 14:02 until now · the extension was not responding in Edge",
    );
  });

  it("drops entries it can not trust, and shows nothing when there are none", () => {
    const parsed = parseToday(answer([
      gap("something-else"), gap("paused", { start: "not a time" }), gap("paused", { end: at(1, 0) }), null, "text",
    ]));
    expect("trackingGaps" in parsed).toBe(false);
    expect("trackingGaps" in parseToday(answer(undefined))).toBe(false);
    const { container } = render(<TrackingGapsSection gaps={parsed.trackingGaps} />);
    expect(container.firstChild).toBeNull();
  });
});

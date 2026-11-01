// @vitest-environment node
// Builds the dashboard for real (into a throwaway folder) and checks what the agent would be given, against the agent's rules in
// device/agent/Dla.Agent/Dashboard/StaticFiles.cs: the agent serves index.html and files directly inside assets/ whose names fit its
// pattern and extensions, adds the token meta tag after the <head> tag, and sends a content security policy that allows only the
// page's own scripts, styles and images (default-src 'self'; img-src 'self'; style-src 'self'; script-src 'self').
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { build } from "vite";
import { afterAll, beforeAll, describe, expect, it } from "vitest";

const FRONTEND = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");

// The agent's rules (StaticFiles.IsAllowedAssetName, ContentTypes, MaxFileBytes, MaxIndexBytes).
const ALLOWED_EXTENSIONS = new Set(["js", "css", "png", "svg", "ico", "webp", "woff2"]);
const RESERVED_DEVICE_NAME = /^(con|prn|aux|nul|com\d|lpt\d)$/i;
const MAX_FILE = 5 * 1024 * 1024;
const MAX_INDEX = 256 * 1024;
// The only web addresses a React build holds: XML namespace names, and the start of React's own "minified error" link. None is ever loaded.
const REACT_STRINGS = new Set([
  "https://react.dev/errors/",
  "http://www.w3.org/2000/svg",
  "http://www.w3.org/1998/Math/MathML",
  "http://www.w3.org/1999/xlink",
  "http://www.w3.org/XML/1998/namespace",
]);

let outDir;
let files; // relative paths with "/"
const read = (rel) => fs.readFileSync(path.join(outDir, rel), "utf8");

function walk(dir, prefix = "") {
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap((e) => (e.isDirectory() ? walk(path.join(dir, e.name), `${prefix}${e.name}/`) : [`${prefix}${e.name}`]));
}

beforeAll(async () => {
  outDir = fs.mkdtempSync(path.join(os.tmpdir(), "dla-dist-test-"));
  // Vitest sets NODE_ENV to "test", which would make React's DEVELOPMENT code go into the build. `npm run build` builds for production.
  const before = process.env.NODE_ENV;
  process.env.NODE_ENV = "production";
  try {
    await build({ root: FRONTEND, mode: "production", logLevel: "silent", build: { outDir, emptyOutDir: true } });
  } finally {
    if (before === undefined) delete process.env.NODE_ENV;
    else process.env.NODE_ENV = before;
  }
  files = walk(outDir);
}, 120_000);

afterAll(() => {
  if (outDir) fs.rmSync(outDir, { recursive: true, force: true });
});

describe("the built dashboard, as the agent will serve it", () => {
  it("is index.html plus files directly inside assets/, and nothing else", () => {
    expect(files).toContain("index.html");
    for (const f of files) expect(f === "index.html" || /^assets\/[^/]+$/.test(f), `${f} is outside what the agent serves`).toBe(true);
  });

  it("every file name fits the agent's name rules and extensions, and every file fits its size cap", () => {
    for (const f of files.filter((x) => x !== "index.html")) {
      const name = f.slice("assets/".length);
      const dot = name.lastIndexOf(".");
      expect(name.length, `${name} length`).toBeGreaterThanOrEqual(4);
      expect(name.length, `${name} length`).toBeLessThanOrEqual(100);
      expect(name, name).toMatch(/^[A-Za-z0-9][A-Za-z0-9._-]*$/);
      expect(name, name).not.toContain("..");
      expect(ALLOWED_EXTENSIONS.has(name.slice(dot + 1)), `${name} extension`).toBe(true);
      expect(RESERVED_DEVICE_NAME.test(name.slice(0, name.indexOf("."))), `${name} is a Windows device name`).toBe(false);
      expect(fs.statSync(path.join(outDir, f)).size, `${name} size`).toBeLessThanOrEqual(MAX_FILE);
    }
    expect(fs.statSync(path.join(outDir, "index.html")).size).toBeLessThanOrEqual(MAX_INDEX);
  });

  it("index.html has a <head> for the agent's meta tag, and no token, no placeholder and no inline script or style", () => {
    const html = read("index.html");
    expect(html).toMatch(/<head[\s>]/i);
    expect(html).not.toMatch(/dla-ui-token|X-DLA-UI-Token|token/i);
    expect(html).not.toMatch(/<script(?![^>]*\ssrc=)[^>]*>/i); // every script has a src
    expect(html).not.toMatch(/<style|\sstyle\s*=|\son[a-z]+\s*=/i);
  });

  it("everything index.html loads is a relative address of a file that is in the build (so 'self' allows it)", () => {
    const html = read("index.html");
    const refs = [...html.matchAll(/\b(?:src|href)\s*=\s*"([^"]*)"/gi)].map((m) => m[1]);
    expect(refs.length).toBeGreaterThanOrEqual(2); // the script and the stylesheet
    for (const ref of refs) {
      expect(ref, "an absolute or protocol-relative address").not.toMatch(/^([a-z][a-z0-9+.-]*:|\/\/)/i);
      expect(files, `${ref} is not in the build`).toContain(path.posix.normalize(ref));
    }
  });

  it("no script or style holds a data: address, eval, or a web address other than React's own strings", () => {
    for (const f of files.filter((x) => /\.(js|css)$/.test(x))) {
      const text = read(f);
      expect(text, `${f} has a data: address`).not.toMatch(/data:[a-z]+\/[a-z0-9.+-]+[;,]/i);
      expect(text, `${f} uses eval`).not.toMatch(/\beval\s*\(|new Function\s*\(/);
      const urls = [...new Set([...text.matchAll(/https?:\/\/[^\s"'`)<>\\]+/gi)].map((m) => m[0]))];
      for (const url of urls) expect(REACT_STRINGS.has(url), `${f} holds ${url}`).toBe(true);
    }
  });

  it("the pictures are separate files in assets/ and are named relative to the script", () => {
    const pngs = files.filter((f) => f.endsWith(".png"));
    const script = read(files.find((f) => /^assets\/index-.*\.js$/.test(f)));
    const css = read(files.find((f) => /^assets\/index-.*\.css$/.test(f)));
    for (const png of pngs) {
      const name = png.slice("assets/".length);
      expect(script, `${name} is not referenced by the script`).toContain(`new URL(\`${name}\`,import.meta.url)`);
    }
    expect(css).not.toMatch(/url\(\s*["']?\s*(\/|[a-z]+:)/i); // no stylesheet picture is root-relative or absolute
  });
});

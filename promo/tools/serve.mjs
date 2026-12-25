// The folder promo/ as a website on this computer, for headless Chrome, with the fonts that may not be passed on. extra: { "/path": file, or a function that
// gets the rest of the path and says which file it is, or a string of JSON }.
import fs from "node:fs";
import http from "node:http";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const promo = path.join(path.dirname(fileURLToPath(import.meta.url)), "..");

// Windows (Segoe UI, Malgun Gothic) and Android (Roboto) faces aren't redistributable: read them from wherever this Mac
// has them (Microsoft Office ships them); missing ones fall back in CSS.
const office = path.join(os.homedir(), "Library/Group Containers/UBF8T346G9.Office"), word = "/Applications/Microsoft Word.app/Contents/Resources/DFonts";
const scan = (dir, depth = 4) => {
  const out = [];
  const walk = (d, n) => {
    let entries = [];
    try { entries = fs.readdirSync(d, { withFileTypes: true }); } catch { return; }
    for (const e of entries) {
      const p = path.join(d, e.name);
      if (e.isDirectory() && n > 0) walk(p, n - 1);
      else if (e.isFile()) out.push(p);
    }
  };
  walk(dir, depth);
  return out;
};
const pool = [...scan(path.join(office, "SolutionPackages")), ...scan(path.join(office, "FontCache"), 5), ...scan(word, 0),
  ...scan("/Library/Fonts", 0), ...scan(path.join(os.homedir(), "Library/Fonts"), 0)];
const pick = (...patterns) => {
  for (const re of patterns) { const hit = pool.find((p) => re.test(path.basename(p)) || re.test(p)); if (hit) return hit; }
  return null;
};
const system = (name) => ["/System/Library/Fonts/" + name].find((p) => fs.existsSync(p)) || null;
export const FACES = {
  "segoe-400": pick(/^segoeui-regular_.*\.woff2?$/i, /^segoeui\.ttf$/i, /CloudFonts\/Segoe UI\/[^/]+\.ttf$/),
  "segoe-600": pick(/^segoeui-semibold_.*\.woff$/i, /^Segoe-UI-Semibold_.*\.woff2$/i, /^seguisb\.ttf$/i),
  "malgun-400": pick(/^malgun\.ttf$/i), "malgun-700": pick(/^malgunbd\.ttf$/i),
  "roboto-400": null, "roboto-700": null,
  "sf-rounded": system("SFNSRounded.ttf"), "sf-mono": system("SFNSMono.ttf"),
};
// Office's cloud copies of Roboto have numeric names: read usWeightClass from the OS/2 table.
const weightOf = (file) => {
  const b = fs.readFileSync(file);
  for (let i = 0, n = b.readUInt16BE(4); i < n; i++) {
    const rec = 12 + i * 16;
    if (b.toString("latin1", rec, rec + 4) === "OS/2") return b.readUInt16BE(b.readUInt32BE(rec + 8) + 4);
  }
  return 400;
};
for (const p of pool.filter((p) => /CloudFonts\/Roboto\/[^/]+\.ttf$/.test(p))) FACES[weightOf(p) >= 600 ? "roboto-700" : "roboto-400"] = p;

// Windows shows Japanese and Chinese in Yu Gothic UI, Microsoft YaHei UI and Microsoft JhengHei. The first two come in collections, and a browser takes
// single fonts only: this copies the tables of the one with this name into a file of its own.
function single(file, wanted) {
  if (!file) return null;
  // Kept in out/, which is never passed on, and used again.
  const kept = path.join(promo, "out/.fonts", wanted.replace(/ /g, "") + ".ttf");
  if (fs.existsSync(kept) && fs.statSync(kept).mtimeMs >= fs.statSync(file).mtimeMs) return kept;
  const b = fs.readFileSync(file);
  if (b.toString("latin1", 0, 4) !== "ttcf") return file;
  for (let f = 0; f < b.readUInt32BE(8); f++) {
    const at = b.readUInt32BE(12 + 4 * f), n = b.readUInt16BE(at + 4), tables = [];
    for (let i = 0; i < n; i++) { const r = at + 12 + 16 * i; tables.push({ head: b.subarray(r, r + 8), tag: b.toString("latin1", r, r + 4), from: b.readUInt32BE(r + 8), length: b.readUInt32BE(r + 12) }); }
    const name = tables.find((t) => t.tag === "name"), said = b.subarray(name.from, name.from + name.length), strings = name.from + b.readUInt16BE(name.from + 4), names = [];
    for (let i = 0; i < said.readUInt16BE(2); i++) { const r = 6 + 12 * i; if (said.readUInt16BE(r + 6) === 4 && said.readUInt16BE(r) === 3) { const s = Buffer.from(b.subarray(strings + said.readUInt16BE(r + 10), strings + said.readUInt16BE(r + 10) + said.readUInt16BE(r + 8))); names.push(s.swap16().toString("utf16le")); } }
    if (!names.includes(wanted)) continue;
    let to = 12 + 16 * n;
    const head = Buffer.alloc(to), parts = [head];
    b.copy(head, 0, at, at + 12);
    tables.forEach((t, i) => { t.head.copy(head, 12 + 16 * i); head.writeUInt32BE(to, 12 + 16 * i + 8); head.writeUInt32BE(t.length, 12 + 16 * i + 12); const pad = (4 - (t.length % 4)) % 4; parts.push(b.subarray(t.from, t.from + t.length), Buffer.alloc(pad)); to += t.length + pad; });
    fs.mkdirSync(path.dirname(kept), { recursive: true });
    fs.writeFileSync(kept, Buffer.concat(parts));
    return kept;
  }
  return null;
}
// Only for those who ask: serve({ …, asian: true }).
const ASIAN = () => ({
  "yugothic-400": single(pick(/^YuGothM\.ttc$/i), "Yu Gothic UI Regular"), "yugothic-700": single(pick(/^YuGothB\.ttc$/i), "Yu Gothic UI Semibold"),
  "yahei-400": single(pick(/^msyh\.ttc$/i), "Microsoft YaHei UI"), "yahei-700": single(pick(/^msyhbd\.ttc$/i), "Microsoft YaHei UI Bold"),
  "jhenghei-400": pick(/^MSJH\.ttf$/i), "jhenghei-700": pick(/^MSJHBD\.ttf$/i),
});

const TYPES = { ".html": "text/html", ".js": "text/javascript", ".mjs": "text/javascript", ".css": "text/css", ".png": "image/png", ".jpg": "image/jpeg",
  ".json": "application/json", ".svg": "image/svg+xml", ".ttf": "font/ttf", ".woff": "font/woff", ".woff2": "font/woff2" };

// Answers with { origin, close }.
export async function serve({ asian = false, ...extra } = {}) {
  const served = { ...extra };
  for (const [name, file] of Object.entries(asian ? { ...FACES, ...ASIAN() } : FACES)) if (file) served["/winfonts/" + name] = file;
  const server = http.createServer((req, res) => {
    const pathname = decodeURIComponent(new URL(req.url, "http://x").pathname), no = () => { res.writeHead(404); res.end(); };
    if (pathname === "/favicon.ico") { res.writeHead(204); res.end(); return; }
    let file = served[pathname];
    if (file === undefined) { const base = Object.keys(served).find((p) => typeof served[p] === "function" && pathname.startsWith(p)); if (base) file = served[base](pathname.slice(base.length)); }
    if (typeof file === "string" && /^[[{]/.test(file)) { res.writeHead(200, { "Content-Type": "application/json" }); res.end(file); return; }
    if (file === undefined) { file = path.join(promo, pathname); if (!file.startsWith(path.resolve(promo))) return no(); }
    if (!file || !fs.existsSync(file) || fs.statSync(file).isDirectory()) return no();
    res.writeHead(200, { "Content-Type": TYPES[path.extname(file)] || "application/octet-stream", "Cache-Control": "max-age=3600" });
    fs.createReadStream(file).pipe(res);
  });
  await new Promise((r) => server.listen(0, "127.0.0.1", r));
  return { origin: "http://127.0.0.1:" + server.address().port, close: () => server.close() };
}

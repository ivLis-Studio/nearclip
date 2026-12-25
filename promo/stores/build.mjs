// Makes the pictures of all stores from the screenshots in promo/out/screens (promo/screens.json says which), with stand-ins for the ones that are not there yet.
//   node stores/build.mjs [--only app-store/iphone-69,google-play] [--langs ko,en] [--pictures here,qr] [--sheets] [--places]
// --sheets: a contact sheet per store and language, too. --places: only say what is found in the screenshots.
import { chromium } from "playwright-core";
import sharp from "sharp";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { serve } from "../tools/serve.mjs";
import { strings, CATALOGS } from "./strings.mjs";
import { STORES, LANGUAGES } from "./pictures.mjs";
import { COPY } from "./copy.mjs";

const promo = path.join(path.dirname(fileURLToPath(import.meta.url)), ".."), out = path.join(promo, "out"), standins = path.join(out, "standins"), argv = process.argv.slice(2), opt = {};
for (let i = 0; i < argv.length; i++) if (argv[i].startsWith("--")) opt[argv[i].slice(2)] = argv[i + 1] && !argv[i + 1].startsWith("--") ? argv[++i] : true;
const plan = JSON.parse(fs.readFileSync(path.join(promo, "screens.json"), "utf8")), screens = path.join(promo, "..", plan.folder);
const langs = opt.langs ? opt.langs.split(",") : LANGUAGES, only = opt.only ? opt.only.split(",") : [""], stores = Object.entries(STORES).filter(([key]) => only.some((o) => key.startsWith(o)));
const wanted = opt.pictures && opt.pictures.split(","), jobs = [];
for (const [key, s] of stores) for (const lang of s.langs || langs) s.series.forEach(([what, , file], n) => { if (!wanted || wanted.includes(what) || opt.places) jobs.push({ key, s, lang, n, what, file: file && file.replace("/", "/" + lang + "/") }); });

const words = Object.fromEntries(LANGUAGES.map((l) => [l, strings(l)])), real = (f) => path.join(screens, f + ".png"), stand = (f) => path.join(standins, f + ".png");
const places = {}, source = (f) => (fs.existsSync(real(f)) ? real(f) : stand(f));
const web = await serve({ asian: true, "/data/plan.json": JSON.stringify(plan), "/data/strings.json": JSON.stringify(words), "/shot/": (rest) => source(rest.replace(/\.png$/, "")) });
const placesUrl = "/data/places.json";
const browser = await chromium.launch({ channel: "chrome", headless: true, timeout: 60000, args: ["--force-color-profile=srgb", "--disable-lcd-text", "--hide-scrollbars", "--font-render-hinting=none"] });
const problems = [];
async function open(url, size, dpr = 1) {
  const page = await browser.newPage({ viewport: { width: size[0], height: size[1] }, deviceScaleFactor: dpr });
  page.on("pageerror", (e) => problems.push(url + ": " + e.message)); page.on("console", (m) => { if (m.type() === "error" && !/404/.test(m.text())) problems.push(url + ": " + m.text()); });
  await page.route("**" + placesUrl, (route) => route.fulfill({ contentType: "application/json", body: JSON.stringify(places) }));
  await page.goto(web.origin + url);
  await page.evaluate(() => window.ready);
  return page;
}
async function each(list, work, width = 4) { const queue = list.slice(); await Promise.all(Array.from({ length: Math.min(width, queue.length) }, async () => { while (queue.length) await work(queue.shift()); })); }

// ---- stand-ins, when what draws them or what is in them has changed
const files = [...new Set(jobs.flatMap((j) => [j.file, ...(j.s.more || []).map((f) => f.replace("/", "/" + j.lang + "/"))]).filter(Boolean))], missing = files.filter((f) => !fs.existsSync(real(f)));
const newest = Math.max(...["screens.json", "stores/standin.js", "stores/standin.css", "stores/standin.html", "stores/strings.mjs", "stores/fonts.css", "film/screens.css"].map((f) => path.join(promo, f)).concat(CATALOGS).map((f) => fs.statSync(f).mtimeMs));
await each(missing.filter((f) => !fs.existsSync(stand(f)) || fs.statSync(stand(f)).mtimeMs < newest), async (f) => {
  const page = await open("/stores/standin.html?file=" + f, [400, 300]), size = await page.evaluate(() => window.SIZE);
  await page.setViewportSize({ width: size[0], height: size[1] });
  await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(r, 60)))));
  fs.mkdirSync(path.dirname(stand(f)), { recursive: true });
  await page.screenshot({ path: stand(f), omitBackground: true });
  await page.close();
});

// ---- where things are in the screenshots
async function look(f) {
  const image = sharp(source(f)), meta = await image.metadata(), { data, info } = await image.ensureAlpha().raw().toBuffer({ resolveWithObject: true }), [w, h] = [info.width, info.height], kind = f.split("/")[0], state = f.split("/")[2], o = { size: [w, h] };
  const at = (x, y) => { const i = (y * w + x) * 4; return [data[i], data[i + 1], data[i + 2], data[i + 3]]; };
  const p = plan.pictures.find((q) => q.file === kind + "/{lang}/" + state + ".png");
  // Pixels per point.
  o.unit = kind === "iphone" ? w / 440 : kind === "ipad" ? w / 1032 : kind === "android" ? w / 411.43 : kind === "android-tablet" ? w / 1280 : kind === "windows" ? (["add", "devices"].includes(state) ? w / 1920 : w / 1280) : 2;
  if (kind === "mac" || kind === "windows") {
    // The window: what is not the wallpaper, without the taskbar.
    const paper = [0xf2, 0xf1, 0xec], end = kind === "windows" ? h - Math.round(48 * o.unit) - 1 : h, free = ([r, g, b, a]) => a < 128 || (kind === "windows" && Math.abs(r - paper[0]) + Math.abs(g - paper[1]) + Math.abs(b - paper[2]) < 7);
    const rowUsed = (y, x0, x1) => { let c = 0; for (let x = x0; x < x1; x += 2) if (!free(at(x, y))) c++; return c * 2; }, colUsed = (x, y0, y1) => { let c = 0; for (let y = y0; y < y1; y += 2) if (!free(at(x, y))) c++; return c * 2; };
    let y0 = 0, y1 = end - 1, x0 = 0, x1 = w - 1;
    while (y0 < end && rowUsed(y0, 0, w) < 0.12 * w) y0++;
    while (y1 > y0 && rowUsed(y1, 0, w) < 0.12 * w) y1--;
    while (x0 < w && colUsed(x0, y0, y1) < 0.5 * (y1 - y0)) x0++;
    while (x1 > x0 && colUsed(x1, y0, y1) < 0.5 * (y1 - y0)) x1--;
    // On Windows that still has the shadow around it. The window begins at the first sharp edge from outside.
    if (kind === "windows" && x1 - x0 < 0.9 * w) {
      const reach = Math.round(44 * o.unit), mean = (n, a, b, get) => { let s = 0, c = 0; for (let i = Math.round(a); i < b; i += 3) { const p = get(n, i), q = get(n - 1, i); s += Math.abs(p[0] - q[0]) + Math.abs(p[1] - q[1]) + Math.abs(p[2] - q[2]); c++; } return s / c; };
      const [mx0, mx1, my0, my1] = [x0 + 0.35 * (x1 - x0), x1 - 0.35 * (x1 - x0), y0 + 0.35 * (y1 - y0), y1 - 0.35 * (y1 - y0)], row = (y, x) => at(x, y), col = (x, y) => at(x, y), sharp1 = 14;
      const seek = (from, dir, a, b, get) => { for (let i = 1; i < reach; i++) if (mean(from + dir * i, a, b, get) > sharp1) return from + dir * i; return from; };
      [y0, y1, x0, x1] = [seek(Math.max(1, y0 - 4), 1, mx0, mx1, row), seek(y1 + 2, -1, mx0, mx1, row) - 1, seek(Math.max(1, x0 - 4), 1, my0, my1, col), seek(Math.min(w - 1, x1 + 2), -1, my0, my1, col) - 1];
    }
    o.box = [x0, y0, x1 - x0 + 1, y1 - y0 + 1]; o.windows = kind === "windows";
  }
  // The rows of a list: where a column near the left edge has another color than the edge itself. In points, from top to bottom.
  if (["iphone", "ipad", "android", "android-tablet"].includes(kind)) {
    const c = Math.round((kind === "ipad" ? 28 : 24) * o.unit), e = Math.round(3 * o.unit); let start = -1; o.runs = [];
    for (let y = 0; y <= h; y++) { const a = y < h && at(c, y), b = y < h && at(e, y), inside = y < h && Math.abs(a[0] - b[0]) + Math.abs(a[1] - b[1]) + Math.abs(a[2] - b[2]) > 7; if (inside && start < 0) start = y; if (!inside && start >= 0) { if (y - start > 26 * o.unit) o.runs.push([start / o.unit, y / o.unit]); start = -1; } }
  }
  // The QR code: the square of 200 points with the most cells that are neither empty nor full of its blue.
  if (state === "add") {
    const cell = Math.max(4, Math.round(8 * o.unit)), cols = Math.floor(w / cell), rows = Math.floor(h / cell), mixed = [];
    for (let cy = 0; cy < rows; cy++) for (let cx = 0; cx < cols; cx++) { let blue = 0, all = 0; for (let y = cy * cell; y < (cy + 1) * cell; y += 2) for (let x = cx * cell; x < (cx + 1) * cell; x += 2) { const [r, g, b] = at(x, y); all++; if (b > r + 55 && b > g + 45 && r < 130) blue++; } mixed.push(blue > 0.12 * all && blue < 0.9 * all ? 1 : 0); }
    const side = Math.round((160 * o.unit) / cell), sum = new Int32Array((cols + 1) * (rows + 1));
    for (let y = 0; y < rows; y++) for (let x = 0; x < cols; x++) sum[(y + 1) * (cols + 1) + x + 1] = mixed[y * cols + x] + sum[y * (cols + 1) + x + 1] + sum[(y + 1) * (cols + 1) + x] - sum[y * (cols + 1) + x];
    let best = [0, 0, 0];
    for (let y = 0; y + side <= rows; y++) for (let x = 0; x + side <= cols; x++) { const s = sum[(y + side) * (cols + 1) + x + side] - sum[y * (cols + 1) + x + side] - sum[(y + side) * (cols + 1) + x] + sum[y * (cols + 1) + x]; if (s > best[0]) best = [s, x, y]; }
    // From there outwards, pixel by pixel, to where nothing of its blue comes for 9 points: that is the white around it.
    const isBlue = (x, y) => { const [r, g, b] = at(x, y); return b > r + 55 && b > g + 45 && r < 130; }, gap = 9 * o.unit, cx = Math.round((best[1] + side / 2) * cell), cy = Math.round((best[2] + side / 2) * cell);
    const box = [best[1] * cell, best[2] * cell, (best[1] + side) * cell, (best[2] + side) * cell];
    const out1 = (from, dir, end, a, b, get) => { let last = from; for (let i = from; dir * (end - i) > 0 && dir * (i - last) < gap; i += dir) { let c = 0; for (let j = Math.round(a); j < b; j += 2) if (get(i, j)) c++; if (c > 1) last = i; } return last; };
    for (let round = 0; round < 3; round++) { const [a, b, c, d] = box, col = (x, y) => isBlue(x, y), row = (y, x) => isBlue(x, y); box[0] = out1(cx, -1, 0, b, d, col); box[2] = out1(cx, 1, w - 1, b, d, col) + 1; box[1] = out1(cy, -1, 0, box[0], box[2], row); box[3] = out1(cy, 1, h - 1, box[0], box[2], row) + 1; }
    if (best[0] > side * side * 0.4 && Math.abs(box[2] - box[0] - box[3] + box[1]) < 6 * o.unit) o.qr = [(box[0] + box[2]) / 2 / o.unit, (box[1] + box[3]) / 2 / o.unit, (box[2] - box[0] + box[3] - box[1]) / 2 / o.unit]; else problems.push(f + ": no QR code found " + JSON.stringify([best, box]));
  }
  // The first row of the history in a window, which is the selected one: from where to where, in points from the upper edge of the window.
  if (o.box && state === "history") {
    const [bx, by, , bh] = o.box, c = Math.round(bx + 13 * o.unit), e = Math.round(bx + 3 * o.unit); let start = -1;
    for (let y = Math.round(by + 100 * o.unit); y < by + bh && !o.row; y++) { const a = at(c, y), b = at(e, y), inside = Math.abs(a[0] - b[0]) + Math.abs(a[1] - b[1]) + Math.abs(a[2] - b[2]) > 9; if (inside && start < 0) start = y; if (!inside && start >= 0) { if (y - start > 36 * o.unit) o.row = [(start - by) / o.unit, (y - by) / o.unit]; start = -1; } }
    if (!o.row) problems.push(f + ": no selected row found");
  }
  // The last line under the code on a computer is its address in the network. In a real screenshot that is the one of some machine for tests.
  if (state === "add" && o.box && o.qr && fs.existsSync(real(f))) {
    const [bx, by, , bh] = o.box, x0 = Math.round(o.qr[0] * o.unit - 118 * o.unit), x1 = Math.round(o.qr[0] * o.unit + 118 * o.unit), from = Math.round((o.qr[1] + o.qr[2] * 0.85) * o.unit), lines = []; let start = -1, blank = 0;
    for (let y = from; y < by + bh - 4 * o.unit; y++) { const p0 = at(Math.max(bx + 2, x0), y); let ink = false; for (let x = x0; x < x1 && !ink; x++) { const p1 = at(x, y); ink = Math.abs(p1[0] - p0[0]) + Math.abs(p1[1] - p0[1]) + Math.abs(p1[2] - p0[2]) > 60; } if (ink) { if (start < 0) start = y; blank = 0; } else if (start >= 0 && ++blank > 3 * o.unit) { lines.push([start, y - blank + 1]); start = -1; blank = 0; } }
    const last = lines[lines.length - 1]; if (lines.length > 2) o.address = { rows: last.map((y) => (y - by) / o.unit), color: at(x0, last[0]).slice(0, 3) };
  }
  // The yellow of the first color in a folder.
  if (state === "folders") { let sx = 0, sy = 0, c = 0; for (let y = 0; y < h; y += 2) for (let x = 0; x < w; x += 2) { const [r, g, b] = at(x, y); if (Math.abs(r - 0xf2) + Math.abs(g - 0xb7) + Math.abs(b - 0x05) < 12) { sx += x; sy += y; c++; } } if (c > 40) o.yellow = [sx / c / o.unit, sy / c / o.unit]; else problems.push(f + ": the yellow #F2B705 is missing"); }
  if (meta.format !== "png") problems.push(f + " is no PNG");
  return o;
}
await each(files, async (f) => { places[f] = await look(f); }, 6);
if (opt.places) for (const f of files) console.log(f, JSON.stringify(places[f], (k, v) => (typeof v === "number" ? Math.round(v * 10) / 10 : v)));

// ---- the pictures
const target = (j) => path.join(out, j.s.file ? j.s.file(j.lang, j.n) : path.join(j.key, j.lang, String(j.n + 1).padStart(2, "0") + "-" + j.what + ".png"));
if (opt.places) { console.log(problems.join("\n")); await browser.close(); web.close(); process.exit(); }
await each(jobs, async (j) => {
  const page = await open("/stores/index.html?store=" + j.key + "&n=" + j.n + "&lang=" + j.lang, j.s.size);
  for (const p of await page.evaluate(() => window.problems)) problems.push(j.key + " " + j.lang + " " + p);
  const shot = await page.screenshot({ omitBackground: !!j.s.clear });
  await page.close();
  const file = target(j);
  fs.mkdirSync(path.dirname(file), { recursive: true });
  if (j.s.clear) { await sharp(shot).png({ compressionLevel: 9 }).toFile(file); return; }
  // The App Store takes no pictures with an alpha channel, and no store needs one.
  if (j.s.round) { const [w, h] = j.s.size; await sharp(shot).ensureAlpha().composite([{ input: Buffer.from("<svg xmlns='http://www.w3.org/2000/svg' width='" + w + "' height='" + h + "'><rect width='" + w + "' height='" + h + "' rx='" + j.s.round + "'/></svg>"), blend: "dest-in" }]).png({ compressionLevel: 9 }).toFile(file); return; }
  await sharp(shot).flatten({ background: "#ffffff" }).removeAlpha().png({ compressionLevel: 9 }).toFile(file);
  if (j.s.half) await sharp(shot).removeAlpha().resize(j.s.size.map((v) => v / 2)[0]).png({ compressionLevel: 9 }).toFile(path.join(out, j.s.half));
  const m = await sharp(file).metadata();
  if (m.width !== j.s.size[0] || m.height !== j.s.size[1]) problems.push(file + " is " + m.width + "x" + m.height);
  if (m.hasAlpha) problems.push(file + " can be seen through");
  if (fs.statSync(file).size > 8e6) problems.push(file + " has " + (fs.statSync(file).size / 1e6).toFixed(1) + " MB");
});
await browser.close(); web.close();

// ---- what goes with them
if (jobs.some((j) => j.key.startsWith("store/art"))) {
  // The icon of the app itself, with its transparent corners.
  await sharp(path.join(promo, "../design/out/icon-windows.svg"), { density: 300 }).resize(300, 300).png().toFile(path.join(out, "store/art/StoreLogo-300x300.png"));
}
if (jobs.some((j) => j.key === "store/screenshots")) {
  const cjk = (l) => l === "ja" || l.startsWith("zh"), said = (l, [what, , , there]) => { const C = COPY[l], c = what === "here" ? C.here[there] || C.here[there.replace("Paste", "")] : C[what], s = C.sub[what]; return [c, Array.isArray(s) ? s : s.all].map((t) => t.join(cjk(l) ? "" : " ")).join(cjk(l) ? "" : " "); };
  fs.writeFileSync(path.join(out, "store/captions.json"), JSON.stringify(Object.fromEntries(LANGUAGES.map((l) => [l, STORES["store/screenshots"].series.map((p) => said(l, p))])), null, 2) + "\n");
}
if (opt.sheets) {
  // All pictures of a store in one language side by side, as the store shows them.
  const sheets = path.join(out, "sheets"); fs.mkdirSync(sheets, { recursive: true });
  const groups = new Map(); for (const j of jobs) { const k = j.key + "|" + j.lang; if (!groups.has(k)) groups.set(k, []); groups.get(k).push(j); }
  for (const [k, list] of groups) {
    const [key, lang] = k.split("|"), s = list[0].s; if (s.series.length < 2 || s.file) continue;
    const tallOnes = s.size[1] > s.size[0], cols = tallOnes ? list.length : list.length > 4 ? 4 : 2, w = tallOnes ? Math.min(420, Math.floor(3200 / cols)) : 780, h = Math.round((w * s.size[1]) / s.size[0]), gap = 14, rows = Math.ceil(list.length / cols);
    const parts = await Promise.all(list.map(async (j, i) => ({ input: await sharp(target(j)).resize(w, h).toBuffer(), left: gap + (i % cols) * (w + gap), top: gap + Math.floor(i / cols) * (h + gap) })));
    await sharp({ create: { width: gap + cols * (w + gap), height: gap + rows * (h + gap), channels: 3, background: "#ffffff" } }).composite(parts).png({ compressionLevel: 9 }).toFile(path.join(sheets, key.replace("/", "-") + "-" + lang + ".png"));
  }
}
console.log(jobs.length + " pictures, " + (files.length - missing.length) + " of " + files.length + " screenshots are real");
if (missing.length) console.log("stand-ins: " + Object.entries(missing.reduce((o, f) => { const [p, l] = f.split("/"); (o[p] = o[p] || new Set()).add(l); return o; }, {})).map(([p, l]) => p + " (" + [...l].join(", ") + ")").join(", "));
if (problems.length) { console.log([...new Set(problems)].join("\n")); process.exitCode = 1; }

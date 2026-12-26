// Makes the pictures of all stores from the screenshots in promo/out/screens (promo/screens.json says which), with stand-ins for the ones that are not there yet.
//   node stores/build.mjs [--only app-store/iphone-69,google-play] [--langs ko,en] [--pictures here,qr] [--sheets] [--places] [--screens folder] [--out folder]
// --sheets: a contact sheet per store and language, too. --places: only say what is found in the screenshots. --screens: screenshots from another folder (one that
// is empty shows everything with stand-ins). --out: put the pictures somewhere else.
import { chromium } from "playwright-core";
import sharp from "sharp";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { serve } from "../tools/serve.mjs";
import { strings, CATALOGS } from "./strings.mjs";
import { STORES, LANGUAGES } from "./pictures.mjs";
import { COPY } from "./copy.mjs";
import { cuts } from "./cuts.mjs";

const promo = path.join(path.dirname(fileURLToPath(import.meta.url)), ".."), argv = process.argv.slice(2), opt = {};
for (let i = 0; i < argv.length; i++) if (argv[i].startsWith("--")) opt[argv[i].slice(2)] = argv[i + 1] && !argv[i + 1].startsWith("--") ? argv[++i] : true;
const out = opt.out ? path.resolve(opt.out) : path.join(promo, "out"), standins = path.join(promo, "out/standins");
const plan = JSON.parse(fs.readFileSync(path.join(promo, "screens.json"), "utf8")), screens = opt.screens ? path.resolve(opt.screens) : path.join(promo, "..", plan.folder);
const langs = opt.langs ? opt.langs.split(",") : LANGUAGES, only = opt.only ? opt.only.split(",") : [""], stores = Object.entries(STORES).filter(([key]) => only.some((o) => key.startsWith(o)));
const wanted = opt.pictures && opt.pictures.split(","), jobs = [];
for (const [key, s] of stores) for (const lang of s.langs || langs) s.series.forEach(([what, , file], n) => { if (!wanted || wanted.includes(what) || opt.places) jobs.push({ key, s, lang, n, what, file: file && file.replace("/", "/" + lang + "/") }); });

const words = Object.fromEntries(LANGUAGES.map((l) => [l, strings(l)])), real = (f) => path.join(screens, f + ".png"), stand = (f) => path.join(standins, f + ".png");
const places = {}, source = (f) => (fs.existsSync(real(f)) ? real(f) : stand(f));
const web = await serve({ asian: true, "/data/plan.json": JSON.stringify(plan), "/data/strings.json": JSON.stringify(words), "/shot/": (rest) => source(rest.replace(/\.png$/, "")) });
const placesUrl = "/data/places.json";
const browser = await chromium.launch({ channel: "chrome", headless: true, timeout: 60000, args: ["--force-color-profile=srgb", "--disable-lcd-text", "--hide-scrollbars", "--font-render-hinting=none"] });
const problems = [], hints = [];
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
  // Lines of text between the columns x0 and x1: from where to where, in pixels. apart: so much has to be empty between two of them. open: with one that y1 cuts.
  const linesOf = (x0, x1, y0, y1, apart, open) => {
    const lines = []; let start = -1, blank = 0;
    for (let y = y0; y < y1; y++) { const p = at(x0, y); let ink = false; for (let x = x0; x < x1 && !ink; x++) { const q = at(x, y); ink = Math.abs(q[0] - p[0]) + Math.abs(q[1] - p[1]) + Math.abs(q[2] - p[2]) > 60; } if (ink) { if (start < 0) start = y; blank = 0; } else if (start >= 0 && ++blank > apart) { lines.push([start, y - blank + 1]); start = -1; blank = 0; } }
    if (open && start >= 0) lines.push([start, y1]);
    return lines;
  };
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
  // On the iPhone and the iPad: the color behind the cards, the one of the field for the search, and the lines between two rows. The row with the filters on the iPhone goes on
  // under its margins. cut: what these cut there, with the color it goes away in. That is a word or an icon, or the whole filter when nothing else is left of it.
  if (kind === "iphone" || kind === "ipad") {
    const u = o.unit, px = (v) => Math.round(v * u), white = (p) => p[0] > 250 && p[1] > 250 && p[2] > 250, dark = (p) => p[0] + p[1] + p[2] < 400;
    o.page = at(px(3), px(300)).slice(0, 3);
    // The lines, in two columns where nothing else is: a thin one with the same color above and below, which is the one of the card.
    const apart = (p, q) => Math.abs(p[0] - q[0]) + Math.abs(p[1] - q[1]) + Math.abs(p[2] - q[2]); o.lines = [];
    for (let y = px(60); y < h - px(60); y++) if ((kind === "ipad" ? [968, 974] : [385, 397]).every((x) => { const [p, a, b] = [0, -4, 4].map((d) => at(px(x), y + d)); return apart(a, b) < 9 && apart(p, a) > 12 && apart(p, a) < 160; }) && !(y / u - o.lines[o.lines.length - 1] < 3)) { o.lines.push(y / u); o.card = o.card || at(px(kind === "ipad" ? 968 : 385), y + 4).slice(0, 3); }
    if (kind === "ipad") o.field = at(px(state === "search" ? 772 : 811), px(54)).slice(0, 3);
    else {
      const column = (x, is, y0, y1) => { let c = 0; for (let y = px(y0); y <= px(y1); y++) if (is(at(px(x), y))) c++; return c; };
      o.cut = [];
      // Under the bar at the lower edge the list goes on.
      if (state === "sent") o.foot = at(px(405), px(866)).slice(0, 3);
      // The middle of the row with the filters, of which the chosen one is blue.
      let from = -1, mid = 0;
      for (let y = px(100); y < px(310) && !mid; y++) { let c = 0; for (let x = 20; x < 420; x++) { const p = at(px(x), y); if (p[2] > 200 && p[0] < 120 && p[1] < 130) c++; } if (c > 45) { if (from < 0) from = y; } else if (from >= 0) { if (y - from > px(26)) mid = (from + y) / 2 / u; from = -1; } }
      if (mid && state !== "add") for (const [margin, dir] of [[20, 1], [420, -1]]) {
        const x = (d) => margin + dir * d, groups = []; let end = 1;
        if (column(x(0.9), white, mid - 14, mid + 14) < 4) continue;
        while (end < 120 && (column(x(end), white, mid - 14, mid + 14) > 3 || column(x(end), dark, mid - 14, mid + 14))) end += 0.25;
        for (let d = 0.5; d < end; d += 0.25) if (column(x(d), dark, mid - 9, mid + 9)) { const g = groups[groups.length - 1]; if (g && d - g[1] < 8) g[1] = d; else groups.push([d, d]); }
        const rest = groups.some(([a]) => a >= 2.5), gone = rest ? groups.find(([a]) => a < 2.5) : [0, end], half = rest ? 10 : 18;
        if (gone) o.cut.push([Math.min(margin, x(gone[1] + 1)), mid - half, gone[1] + 1, 2 * half, rest ? [255, 255, 255] : o.page]);
      }
    }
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
  // On Android a list goes on below the picture, which ends between two of these: the rows, and the lines of text outside of them. Then the filters above the list, a
  // second sign for the network that the emulator shows on a tablet, and half a line at the very end of the screen.
  if (kind.startsWith("android")) {
    const u = o.unit, W = w / u, points = (list) => list.map((l) => l.map((v) => v / u)), page = at(Math.round(3 * u), Math.round(225 * u)), far = (p) => Math.abs(p[0] - page[0]) + Math.abs(p[1] - page[1]) + Math.abs(p[2] - page[2]);
    const across = (y0, y1, x0, x1, min, gap) => { const out = []; let on = -1, blank = 0; for (let x = Math.round(x0 * u); x <= x1 * u; x++) { let ink = false; for (let y = Math.round(y0 * u); y <= y1 * u && !ink && x < x1 * u; y++) ink = far(at(x, y)) > min; if (ink) { if (on < 0) on = x; blank = 0; } else if (on >= 0 && (++blank > gap * u || x >= x1 * u)) { out.push([on, x - blank + 1]); on = -1; blank = 0; } } return points(out); };
    o.page = page.slice(0, 3);
    if (state !== "add") {
      const boxes = o.runs.filter(([a]) => a > 190), ink = points(linesOf(Math.round(20 * u), Math.round((W - 17) * u), Math.round(190 * u), h, 2 * u)); o.rows = [];
      for (const [a, z] of boxes.concat(ink).sort((p, q) => p[0] - q[0])) { const l = o.rows[o.rows.length - 1]; if (l && a <= l[1] + 1) l[1] = Math.max(l[1], z); else o.rows.push([a, z]); }
      if (state !== "devices") o.chips = across(156.4, 156.4, 0, W, 20, 1).map(([a, z]) => [a - 5.4, z > W - 1 ? 2 * W : z + 5.4]);
      if (state === "history" && kind === "android") { const end = points(linesOf(Math.round(16 * u), Math.round(140 * u), Math.round((boxes[boxes.length - 1][1] + 2) * u), h, 2 * u, true)); if (end.length) o.tail = end[0][0]; }
    }
    // One more of these: in the sign for the mobile network, the one before the battery, the emulator shows a gap with an exclamation mark when it has no connection there.
    // weak: where the sign ends, and the color of the battery next to it.
    const signs = across(9, 17, W - 130, W - 8, 60, 1.2), [mobile, battery] = signs.slice(-2);
    if (signs.length > 2 && across(10.5, 17, mobile[0] - 1, mobile[1] + 1, 60, 0.4).length === 2) o.weak = [mobile[1], ...at(Math.round(((battery[0] + battery[1]) / 2) * u), Math.round(13 * u)).slice(0, 3)];
    if (signs.length > 1 && Math.abs(signs[0][1] - signs[0][0] - signs[1][1] + signs[1][0]) < 1.2 && signs[1][0] - signs[0][1] < 5) o.twice = signs[0];
  }
  // The first row of the history in a window, which is the selected one: from where to where, in points from the upper edge of the window.
  if (o.box && state === "history") {
    const [bx, by, , bh] = o.box, c = Math.round(bx + 13 * o.unit), e = Math.round(bx + 3 * o.unit); let start = -1;
    for (let y = Math.round(by + 100 * o.unit); y < by + bh && !o.row; y++) { const a = at(c, y), b = at(e, y), inside = Math.abs(a[0] - b[0]) + Math.abs(a[1] - b[1]) + Math.abs(a[2] - b[2]) > 9; if (inside && start < 0) start = y; if (!inside && start >= 0) { if (y - start > 36 * o.unit) o.row = [(start - by) / o.unit, (y - by) / o.unit]; start = -1; } }
    if (!o.row) problems.push(f + ": no selected row found");
    // On the Mac: the rows of the list, from their first line to their last one, and the color behind them.
    if (kind === "mac") {
      o.list = []; for (const [a, z] of linesOf(Math.round(bx + 60 * o.unit), Math.round(bx + 330 * o.unit), Math.round(by + 100 * o.unit), by + bh - 2, 1.5 * o.unit).map((l) => l.map((y) => (y - by) / o.unit))) { const r = o.list[o.list.length - 1]; if (r && a - r[1] < 11) r[1] = z; else o.list.push([a, z]); }
      o.back = at(bx + Math.round(6 * o.unit), by + Math.round(bh / 2)).slice(0, 3);
    }
    // The lines of text in the list, right of the pictures.
    if (kind === "windows") o.text = linesOf(Math.round(bx + 84 * o.unit), Math.round(bx + 270 * o.unit), Math.round(by + 100 * o.unit), Math.round(by + 470 * o.unit), 1.5 * o.unit).map((l) => l.map((y) => (y - by) / o.unit));
  }
  // On Windows and Android the white plate around the code always is as large, while the code in it is not: from the code outwards to where the white ends.
  if ((kind === "windows" || kind.startsWith("android")) && o.qr) {
    const [cx, cy, s] = o.qr.map((v) => v * o.unit), white = (x, y) => Math.min(...at(Math.round(x), Math.round(y)).slice(0, 3)) > 251;
    const reach = (dx, dy) => [-0.3, 0, 0.3].map((t) => { let i = Math.round(s / 2 + 2 * o.unit); while (i < s / 2 + 40 * o.unit && white(cx + dx * i + dy * t * s, cy + dy * i + dx * t * s)) i++; return i; }).sort((a, b) => a - b)[1];
    const [l, r, t, b] = [reach(-1, 0), reach(1, 0), reach(0, -1), reach(0, 1)];
    if (Math.max(l, r, t, b) - Math.min(l, r, t, b) < 6 * o.unit) o.plate = [(cx + (r - l) / 2) / o.unit, (cy + (b - t) / 2) / o.unit, (l + r + t + b) / 2 / o.unit]; else problems.push(f + ": no white plate around the code found");
  }
  // The lines of text under the code. On a computer the last one is its address in the network. In a real screenshot that is the one of some machine for tests.
  if (state === "add" && o.qr && (o.box || o.plate)) {
    const [bx, by, , bh] = o.box || [0, 0, w, 560 * o.unit], x0 = Math.round(o.qr[0] * o.unit - 118 * o.unit), x1 = Math.round(o.qr[0] * o.unit + 118 * o.unit), from = Math.round((o.plate ? o.plate[1] + o.plate[2] / 2 + 5 : o.qr[1] + o.qr[2] * 0.85) * o.unit), lines = linesOf(Math.max(bx + 2, x0), x1, from, Math.round(by + bh - 4 * o.unit), (o.plate ? 1.5 : 3) * o.unit);
    const rows = lines.map((l) => l.map((y) => (y - by) / o.unit)), color = at(x0, from).slice(0, 3);
    if (o.box && fs.existsSync(real(f))) { if (lines.length > 2) o.address = { rows: rows[rows.length - 1], color }; else if (kind === "windows") problems.push(f + ": the address of the computer is not found"); }
    if (o.plate) o.under = { rows, color };
  }
  // The button of the notice for a code that types it into the browser, in points from the corner of the notice: the rows in which the color of the app goes on for long.
  if (state === "code" && o.box) {
    const [bx, by, bw, bh] = o.box, rows = [];
    for (let y = by; y < by + bh; y++) { let a = -1, z = -1; for (let x = bx; x < bx + bw; x++) { const [r, g, b] = at(x, y); if (b > 200 && r < 120 && g < 130) { if (a < 0) a = x; z = x; } } if (z - a > 60 * o.unit) rows.push([y, a, z]); }
    if (rows.length > 20 * o.unit) { const mid = rows[rows.length >> 1]; o.button = [(mid[1] - bx) / o.unit, (rows[0][0] - by) / o.unit, (mid[2] - mid[1] + 1) / o.unit, (rows[rows.length - 1][0] - rows[0][0] + 1) / o.unit]; } else problems.push(f + ": the button for the code is missing");
  }
  // What stands in the row above the cards of a computer, right of the field for the search: from where to where, in points from the left, the color behind it and the one of
  // the field. On the Mac the folders are pills that stand closer together, and the green dot belongs to the words after it.
  if (["mac", "windows"].includes(kind) && ["bar", "search", "folders"].includes(state)) {
    const [bx, by, bw] = o.box, mac = kind === "mac", gap = mac ? 3.6 : 9, y0 = Math.round(by + 22 * o.unit), y1 = Math.round(by + (mac ? 45 : 40) * o.unit), back = at(Math.round(bx + 292 * o.unit), y0), words = []; let start = -1, blank = 0;
    for (let x = Math.round(bx + 292 * o.unit); x <= bx + bw; x++) { let ink = false; for (let y = y0; y < y1 && !ink && x < bx + bw; y++) { const p = at(x, y); ink = Math.abs(p[0] - back[0]) + Math.abs(p[1] - back[1]) + Math.abs(p[2] - back[2]) > 24; } if (ink) { if (start < 0) start = x; blank = 0; } else if (start >= 0 && (++blank > gap * o.unit || x === bx + bw)) { words.push([(start - bx) / o.unit, (x - blank + 1 - bx) / o.unit]); start = -1; blank = 0; } }
    if (mac) for (let i = words.length - 2; i >= 0; i--) if (words[i][1] - words[i][0] > 4 && words[i][1] - words[i][0] < 9 && words[i + 1][0] - words[i][1] < 9) words.splice(i, 2, [words[i][0], words[i + 1][1]]);
    o.strip = { words, color: back.slice(0, 3), field: at(Math.round(bx + 248 * o.unit), Math.round(by + 33 * o.unit)).slice(0, 3) };
  }
  // The colors of the two halves of the settings on the Mac.
  if (kind === "mac" && state === "devices") [o.side, o.main] = [8, 244].map((x) => at(o.box[0] + Math.round(x * o.unit), o.box[1] + Math.round(212 * o.unit)).slice(0, 3));
  // The color behind the list of pages in the settings on Windows.
  if (kind === "windows" && state === "devices") o.pages = at(o.box[0] + Math.round(6 * o.unit), o.box[1] + Math.round(138 * o.unit)).slice(0, 3);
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
  // Words of a screenshot that are cut by what stands over it, or by the edge of the picture.
  const [unit, covers, own] = await page.evaluate(() => { const u = new DOMMatrix(getComputedStyle(document.getElementById("stage")).transform).a, all = (c) => [...document.querySelectorAll(c)].map((e) => { const r = e.getBoundingClientRect(); return [r.x, r.y, r.width, r.height, Math.min(parseFloat(getComputedStyle(e).borderTopLeftRadius) * u, r.height / 2)]; }); return [u, all(".pop"), all(".own")]; });
  for (const c of cuts(await sharp(shot).removeAlpha().raw().toBuffer({ resolveWithObject: true }), covers, own, unit)) hints.push(j.key + " " + j.lang + " " + j.what + ": " + c);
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
// Two of them are right: on the iPad a sheet stands over the darkened page, as in the app itself, and in the graphic for Google Play the row ends on the frame of the phone.
const seen = hints.filter((t) => !/^(app-store\/ipad-13 \S+ qr|google-play\/feature \S+ feature): at the outline/.test(t));
if (seen.length) console.log("look here, a word may be cut:\n" + seen.sort().join("\n"));
if (problems.length) { console.log([...new Set(problems)].join("\n")); process.exitCode = 1; }

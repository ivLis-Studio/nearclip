// One picture of a store: /stores/index.html?store=app-store/iphone-69&n=0&lang=ko. Every series is one long floor in the three colors of the film. The words
// stand on top, a track runs under them through all pictures, the closed clip rides on it from one into the next, and a branch goes down into the
// screen. The screens are the real screenshots (/shot/…), or stand-ins. What is shown larger next to them is drawn with the same words.
import { COPY } from "./copy.mjs";
import { STORES } from "./pictures.mjs";

const q = new URLSearchParams(location.search), key = q.get("store"), n = +q.get("n") || 0, lang = q.get("lang") || "ko", store = STORES[key], [W, H] = store.size, series = store.series;
const [what, field, file, there] = series[n];
document.documentElement.lang = lang;
const { el, path } = F, C = COPY[lang], B = NC_ICONS.brand, IRIS = "#4c5bf5", INK = "#101114", PAPER = "#f2f1ec";
const stage = document.getElementById("stage"), problems = (window.problems = []);
const esc = (s) => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;");
const px = (o) => Object.fromEntries(Object.entries(o).map(([k, v]) => [k, typeof v === "number" ? v + "px" : v]));
const box = (x, y, w, h, more) => Object.assign(px({ left: x, top: y, width: w, height: h }), more);
const json = async (url) => (await fetch(url)).json();

window.ready = (async () => {
  const plan = await json("/data/plan.json"), words = (await json("/data/strings.json"))[lang], places = await json("/data/places.json"), T = plan.texts[lang], group = file && (plan.pictures.find((p) => p.file.startsWith(file.split("/")[0] + "/")) || {}).group;
  const self = file && plan.pictures.find((p) => p.file.startsWith(file.split("/")[0] + "/")).self, own = file && { iphone: words.apple.thisIphone, ipad: words.apple.thisIpad, mac: words.apple.thisMac, windows: words.windows.ThisPC, android: words.android.this_phone, "android-tablet": words.android.this_tablet }[file.split("/")[0]];
  const win = (file || "").startsWith("windows");
  const names = Object.assign({}, T[group || "all"], file && file.startsWith("android-tablet") ? { tablet: T.all.androidTablet } : {}), onDroid = store.device && store.device.startsWith("android"), isWindows = store.device === "windows";
  const sym = (name, size, color = "currentColor") => "<i class='sym' style=\"width:" + size + "px;height:" + size + "px;background:" + color + ";-webkit-mask-image:url(/assets/symbols/" + name + ".png);mask-image:url(/assets/symbols/" + name + ".png)\"></i>";
  const ico = (from, name, size) => "<i class='ico" + (from === "f" ? " mono" : "") + "' style='width:" + size + "px;height:" + size + "px'>" + (NC_ICONS[from][name] || "") + "</i>";
  const shotUrl = (f = file) => "/shot/" + f.replace("/", "/" + lang + "/") + ".png", place = (f = file) => places[f.replace("/", "/" + lang + "/")] || {};

  // ---------------------------------------------------------------- the kit
  // Everything is laid out in units: the picture is `wide` of them wide.
  let UW = 1320, UH = 0;
  function floor(wide, color = field) {
    UW = wide; UH = (H / W) * wide;
    Object.assign(stage.style, px({ width: UW, height: UH }), { transform: "scale(" + W / UW + ")" });
    stage.className = "f-" + color;
  }
  const on = (color) => (color === "iris" ? INK : IRIS);
  // The claim, as large as the width allows, but not larger than cap.
  function claim(lines, { x, y, w, cap, align = "left" }) {
    const c = el("div.claim", { style: box(x, y, "max-content", "max-content", { fontSize: "100px" }) }, stage), rows = lines.map((t) => el("div", { text: t, style: { width: "max-content" } }, c));
    const widest = Math.max(...rows.map((r) => r.offsetWidth)), size = Math.min(cap, (100 * w) / widest);
    c.style.fontSize = size + "px";
    if (align === "right") Object.assign(c.style, { left: "auto", right: UW - x + "px", textAlign: "right" }), rows.forEach((r) => (r.style.marginLeft = "auto"));
    const right = Math.max(...rows.map((r) => r.getBoundingClientRect().right)) / (W / UW);
    if (right > UW - 0.04 * UW + 1) problems.push(what + ": the claim ends " + Math.round(UW - right) + " units before the edge");
    if (c.scrollWidth > c.offsetWidth + 1) problems.push(what + ": the claim runs over");
    return { node: c, size, bottom: y + c.offsetHeight, w: c.offsetWidth };
  }
  // A calmer tone of each field for the line under the claim, with a contrast of at least 4.5 to 1.
  const TONE = { iris: "#f1f2ff", paper: "#55565c", ink: "#a9abb5" }, FIELDS = { iris: IRIS, paper: PAPER, ink: INK };
  const light = (c) => { const [r, g, b] = [1, 3, 5].map((i) => { const v = parseInt(c.slice(i, i + 2), 16) / 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; }); return 0.2126 * r + 0.7152 * g + 0.0722 * b; };
  const contrast = (a, b) => { const [x, y] = [light(a), light(b)].sort((m, n) => n - m); return (x + 0.05) / (y + 0.05); };
  if (TONE[field] && contrast(TONE[field], FIELDS[field]) < 4.5) problems.push(what + ": the line under the claim has too little contrast");
  // Icon and name, small, in the colors of the field. h: the height of the icon.
  function brand(x, y, h, color = field) {
    const b = el("div.brand", { style: box(x, y, "max-content", h, { gap: h * 0.24 + "px", fontSize: h * 0.72 + "px", color: color === "paper" ? INK : "#fff" }) }, stage);
    const i = el("i", { style: px({ width: h, height: h, borderRadius: h * 0.225 }) }, b, color === "iris" ? B.glyph : B.tile);
    // On its own color the icon is a white tile with the glyph in Iris.
    if (color === "iris") { i.innerHTML = B.glyphIris; i.style.background = "#fff"; }
    el("span", { text: "Nearclip" }, b);
    return b;
  }
  // The claim and the line under it. The claim ends at the same height on every picture of a series and in every language, so that nothing jumps when
  // somebody swipes. h: how high two lines of it are. one: the line under it stays on one line where there is room.
  const CJK = lang === "ja" || lang.startsWith("zh");
  // flat: the claim itself is one line, too.
  // named: how high the icon with the name above the claim is, nameY: where it begins. cap: the largest size of the claim.
  // subW: how wide the line under it may be, limit: where it has to end. Two lines that would go below that push the claim up a little.
  function head({ x, y, w, h, sub, gap, one = false, named = 0, nameY = y, flat = false, cap = Infinity, subW = w, limit = Infinity }) {
    const under = C.sub[what], text = Array.isArray(under) ? under : under[group === "apple" ? "apple" : "all"], s = el("div.sub", { style: box(x, y, "max-content", "max-content", { fontSize: sub + "px", color: TONE[field] }) }, stage);
    const fill = (list) => { s.textContent = ""; const r = list.map((t) => el("div", { text: t, style: { width: "max-content" } }, s)); return Math.max(...r.map((n) => n.offsetWidth)); };
    let wide = one ? fill([text.join(CJK ? "" : " ")]) : Infinity;
    if (wide > subW * 1.08) wide = fill(text);
    const fs = Math.min(sub, (sub * subW) / wide); s.style.fontSize = fs + "px";
    if (fs < sub * 0.8) problems.push(what + ": the line under the claim gets too small (" + Math.round((100 * fs) / sub) + " %)");
    h -= Math.max(0, y + h + gap + s.offsetHeight - limit);
    const lines = flat ? [claims().join(CJK ? "" : " ")] : claims(), c = el("div.claim", { style: box(x, y, "max-content", "max-content", { fontSize: "100px" }) }, stage), rows = lines.map((t) => el("div", { text: t, style: { width: "max-content" } }, c));
    const room = named ? y + h - nameY - named * 1.34 : h, widest = Math.max(...rows.map((r) => r.offsetWidth)), size = Math.min(cap, (100 * room) / c.offsetHeight, (100 * w) / widest);
    c.style.fontSize = size + "px"; c.style.top = y + h - c.offsetHeight + "px";
    if (named) brand(x + size * 0.02, Math.max(nameY, y + h - c.offsetHeight - named * 1.5), named);
    Object.assign(s.style, px({ left: x + size * 0.03, top: y + h + gap }));
    for (const [node, name] of [[c, "claim"], [s, "line under the claim"]]) for (const r of node.children) if (x + r.offsetWidth > UW * 0.96 + 2) problems.push(what + ": the " + name + " comes too near to the edge");
    return { claim: c, sub: s, size, bottom: y + h + gap + s.offsetHeight, right: x + Math.max(c.offsetWidth, s.offsetWidth), subRight: x + s.offsetWidth };
  }
  const svg = () => el("svg", { width: 1, height: 1, style: { position: "absolute", left: "0", top: "0", overflow: "visible" } }, stage);
  function track(points, { band = 112, r = 170, color = on(field) } = {}) { const p = path(points, r); el("path", { d: p.d, fill: "none", stroke: color, "stroke-width": band }, svg()); return p; }
  // The clip on its way: closed, with the three bars of the app icon.
  function clip(x, y, k = 1) {
    const c = el("div.abs", { style: box(x - 150 * k, y - 184 * k, 300 * k, 368 * k, { borderRadius: 65 * k + "px", background: "#fff", boxShadow: "0 0 0 " + 3 * k + "px rgba(16,17,20,0.14)" }) }, stage);
    for (const [bx, by, bw, bh] of [[54.5, 88.6, 190.9, 34.1], [54.5, 156.8, 190.9, 34.1], [54.5, 224.9, 119.3, 34.1]]) el("i.abs", { style: box(bx * k, by * k, bw * k, bh * k, { borderRadius: (bh * k) / 2 + "px", background: "#c9cefc" }) }, c);
    return c;
  }
  // A closed clip as the subject of a picture: large, with a small lock on its corner.
  function sealed(x, y, k) {
    clip(x, y, k);
    const d = 138 * k, cx = x + 150 * k - d * 0.62, cy = y + 184 * k - d * 0.62;
    el("div.abs", { style: box(cx, cy, d, d, { borderRadius: "50%", background: on(field), boxShadow: "0 0 0 " + 11 * k + "px #fff", color: "#fff", display: "flex", alignItems: "center", justifyContent: "center" }) }, stage, win ? ico("f", "lock_closed_filled_16", d * 0.56) : onDroid ? ico("m", "lock", d * 0.56) : sym("lock.fill", d * 0.52));
  }
  const FRAME = { iphone: { w: 440, h: 956, b: 11, r: 70, sr: 60 }, ipad: { w: 1032, h: 1376, b: 22, r: 50, sr: 30 }, android: { w: 411.43, h: 891.43, b: 9, r: 50, sr: 42 }, "android-tablet": { w: 1280, h: 800, b: 20, r: 40, sr: 22 } };
  // A device with its screenshot, seen straight from the front. k: units per point.
  function device(kind, x, y, k, f = file) {
    const d = FRAME[kind], dark = field === "ink" ? "#3b3c42" : "#17181b";
    el("div.abs", { style: box(x - d.b * k, y - d.b * k, (d.w + 2 * d.b) * k, (d.h + 2 * d.b) * k, { borderRadius: d.r * k + "px", background: dark }) }, stage);
    const s = el("div.abs", { style: box(x, y, d.w * k, d.h * k, { borderRadius: d.sr * k + "px", overflow: "hidden", background: "#f2f2f7" }) }, stage);
    el("img.shot", { src: shotUrl(f), style: box(0, 0, d.w * k, d.h * k) }, s);
    if (kind === "iphone") el("div.abs", { style: box((d.w / 2 - 61) * k, 13 * k, 122 * k, 36 * k, { borderRadius: 18 * k + "px", background: "#000" }) }, s);
    if (kind === "android") el("div.abs", { style: box((d.w / 2 - 11) * k, 13 * k, 22 * k, 22 * k, { borderRadius: "50%", background: "#000" }) }, s);
    return { x, y, k, w: d.w * k, h: d.h * k, screen: s, at: (px1, py) => [x + px1 * k, y + py * k] };
  }
  // A window or the row of cards out of a screenshot: the piece [x, y, w, h] of it in pixels, so large that one pixel is k units.
  function piece(f, [sx, sy, sw, sh], x, y, k, { r = 0, line = 0 } = {}) {
    const s = el("div.abs", { style: box(x, y, sw * k, sh * k, { overflow: "hidden", borderRadius: r + "px", boxShadow: line ? "0 0 0 " + line + "px rgba(16,17,20,0.18)" : "none" }) }, stage), size = place(f).size;
    el("img.shot", { src: shotUrl(f), style: box(-sx * k, -sy * k, size[0] * k, size[1] * k) }, s);
    return s;
  }
  const pops = [];
  const pop = (x, y, w, h, k, html, { r = 20, cls = "", bg } = {}) => { const p = el("div.pop.edge3" + cls, { style: box(x, y, w, h, { borderRadius: r + "px" }) }, stage); if (bg) p.style.background = bg; const inner = el("div.abs", { style: { left: "0", top: "0", width: w / k + "px", height: h / k + "px", transformOrigin: "0 0", transform: "scale(" + k + ")" } }, p, html); pops.push(inner); return p; };
  const DEV = { mac: "laptopcomputer", work: group === "apple" ? "desktopcomputer" : "pc", phone: group === "apple" ? "iphone" : "smartphone", tablet: "ipad" };
  // The clip, open: a line of text with where it is from.
  const rowOf = (id, font) => { const f = file.split("/")[0], raw = plan.items.find((i) => i.id === id), i = Object.assign({}, raw, (raw.on || {})[f]), app = i.app ? Object.assign({}, T.apps, plan.apps[group])[i.app] + " · " : "", when = i.days ? new Intl.RelativeTimeFormat(lang, { numeric: "auto" }).format(-i.days, "day") : words.apple.now; return row(T.items[id].replace(/\s+/g, " "), i.from, app + when, font); };
  const row = (title, from, when, font = "var(--apple)", icon) => "<div style='display:flex;align-items:center;gap:14px;height:100%;padding:0 18px;font-family:" + font + "'>" + (icon || "<div style='width:48px;height:48px;border-radius:11px;background:#efeff0;color:#8a8a8e;display:flex;align-items:center;justify-content:center;flex:none'>" + sym("text.alignleft", 21) + "</div>") + "<div style='min-width:0;flex:1'><b class='cut fit' style='display:block;font-size:19.5px;font-weight:600;line-height:25px;letter-spacing:-0.2px'>" + esc(title) + "</b><span style='display:flex;align-items:center;gap:5px;font-size:14px;line-height:19px;color:#8a8a8e;margin-top:1px;white-space:nowrap'>" + sym(DEV[from], 14) + esc((from === self ? own : names[from]) + " · " + when) + "</span></div></div>";
  function qrCode(x, y, size, mark = true) { const p = el("div.abs", { style: box(x, y, size, size, { background: "#fff", borderRadius: size * 0.08 + "px" }) }, stage, B.qrSite); p.firstChild.setAttribute("style", "position:absolute;left:0;top:0;width:100%;height:100%"); if (mark) el("div.abs", { style: { left: "40%", top: "40%", width: "20%", height: "20%", borderRadius: size * 0.045 + "px", overflow: "hidden" } }, p, B.tile); return p; }
  const key = (label, x, y, w, h, size) => { el("div.abs", { style: box(x, y + h * 0.07, w, h, { borderRadius: h * 0.19 + "px", background: field === "ink" ? "#000" : "#000" }) }, stage); el("div.abs", { text: label, style: box(x, y, w, h, { borderRadius: h * 0.19 + "px", background: "#26272d", color: "#fff", display: "flex", alignItems: "center", justifyContent: "center", font: "600 " + size + "px/1 " + (isWindows ? "var(--win)" : "var(--apple)") }) }, stage); };
  const claims = () => (what === "here" ? C.here[there] || C.here[there.replace("Paste", "")] : C[what]);
  // Texts that are a little too long for their place get smaller, down to 70 %, before they are cut.
  // An ellipsis comes for the smallest part of a pixel, so the letters themselves are measured, and not scrollWidth, which is rounded.
  const over = (e) => { const r = document.createRange(); r.selectNodeContents(e); return r.getBoundingClientRect().right > e.getBoundingClientRect().right + 0.01 || e.scrollWidth > e.clientWidth + 0.5; };
  const fit = () => document.querySelectorAll(".fit").forEach((e) => { const full = parseFloat(getComputedStyle(e).fontSize); let s = full; while (over(e) && s > full * 0.7) { s -= full * 0.02; e.style.fontSize = s + "px"; } if (over(e)) problems.push(what + ": '" + e.textContent.slice(0, 30) + "' is cut"); });
  const last = n === series.length - 1;

  Object.assign(window.STAGE = {}, { W, H });
  const kit = { isApple: group === "apple", win, head, brand, sealed, B, C, self, own, plan, words, places, place, T, C, names, n, what, field, file, there, last, series, store, lang, el, esc, box, stage, problems, sym, ico, floor, claim, claims, track, clip, device, piece, pop, row, rowOf, qrCode, key, on, onDroid, isWindows, IRIS, INK, PAPER, FRAME, size: () => [UW, UH], shotUrl };
  const { LAYOUTS } = await import("./layouts.js");
  await document.fonts.ready;
  const probe = "가あ汉漢Aa"; await Promise.all(["800 40px Pretendard", "800 40px 'Pretendard JP'", "900 40px 'Noto Sans SC Variable'", "900 40px 'Noto Sans TC Variable'", "800 40px Latin"].map((f) => document.fonts.load(f, probe + [C.photo, C.code, C.table, C.search, C.folders, C.oops, C.qr, C.secret, C.line].flat().join("") + Object.values(C.here).flat().join("")).catch(() => 0)));
  LAYOUTS[store.layout](kit);
  // The fonts of the screens are only loaded when something uses them, and what fits depends on them.
  document.body.offsetWidth; await document.fonts.ready; await new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))); await document.fonts.ready;
  fit();
  for (const i of pops) if (i.scrollWidth > i.clientWidth + 1 || i.scrollHeight > i.clientHeight + 1) problems.push(what + ": what is shown larger runs over");
  await Promise.all([...document.images].map((i) => i.decode().catch(() => problems.push(what + ": no picture " + i.src))));
  await new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)));
})();

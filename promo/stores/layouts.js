// Where things stand on the pictures: once for upright screens (phones and the iPad), for tablets on their side, for the windows of computers, and for the
// graphic of Google Play, the banners and the art. The clips on the track are given for a whole series, in pictures from its beginning, so that one can be half in one and half in the next.
export const LAYOUTS = { tall, tablet, wide, feature, banner, art, site };

const LISBON = "/assets/lisbon.jpg", BLUE = "rgba(76,91,245,.13)";
const badge = (inner, s, r) => "<div style='width:" + s + "px;height:" + s + "px;border-radius:" + r + "px;background:" + BLUE + ";color:var(--iris);display:flex;align-items:center;justify-content:center;flex:none'>" + inner + "</div>";
// Cards as they are in the history, 242 by 258 points.
const cardHead = (K, icon, title, sub) => "<div style='display:flex;align-items:center;gap:9px;height:50px;padding:0 12px'>" + badge(icon, 28, 8) + "<div style='min-width:0'><b class='cut fit' style='display:block;font-size:12.5px;font-weight:600;line-height:16px'>" + K.esc(title) + "</b>" + (sub ? "<span style='font-size:11px;line-height:14px;color:#8a8a8e;display:block'>" + K.esc(sub) + "</span>" : "") + "</div></div>";
const colorCard = (K) => cardHead(K, K.deviceIcon("mac", 15), K.self === "mac" ? K.own : K.names.mac) + "<div style='position:absolute;left:0;right:0;top:50px;bottom:0;background:#f2b705;padding:12px 14px;font:600 24px/30px var(--mono);color:#000'>#F2B705</div>";
const phoneIcon = (K) => (K.win ? K.ico("f", "phone", 17) : K.deviceIcon("phone", 15));
// The photo has the same age in the list behind it.
const photoCard = (K) => cardHead(K, phoneIcon(K), K.names.phone, K.ago("minute", K.plan.items.find((i) => i.id === "photo").minutes)) + "<img src='" + LISBON + "' style='position:absolute;left:0;top:50px;width:100%;height:calc(100% - 50px);object-fit:cover;object-position:42% 50%'>";
const digits = (K, x, y, w, gap, count = 6) => [...K.T.code].forEach((d, i) => { const b = (w - 5 * gap) / 6; K.el("div.abs", { text: i < count ? d : "", style: K.box(x + i * (b + gap), y, b, b * 1.24, { borderRadius: b * 0.13 + "px", boxShadow: "inset 0 0 0 " + b * 0.045 + "px #1b1b1b", background: "#fff", color: "#1b1b1b", display: "flex", alignItems: "center", justifyContent: "center", font: "600 " + b * 0.7 + "px/1 var(--win)" }) }, K.stage); });
function pointer(K, x, y, k) { K.el("svg", { width: 1, height: 1, style: { position: "absolute", left: x + "px", top: y + "px", overflow: "visible", transform: "scale(" + k + ")", transformOrigin: "0 0" } }, K.stage, "<path d='M0 0V17.2L4 13.6L6.7 19.9L9.6 18.7L6.9 12.5H12.4Z' fill='#fff' stroke='#000' stroke-width='1.1' stroke-linejoin='round'/>"); }
// On the button of the notice that types the code, right of its words. x, y: where the notice stands, k: units per point of it.
function press(K, [a, b, w, h], x, y, k, size) { pointer(K, x + (a + w * 0.93) * k, y + (b + h * 0.6) * k, size); }
function corners(K, x, y, s, len, t, color) { [[0, 0], [1, 0], [0, 1], [1, 1]].forEach(([a, b]) => K.el("div.abs", { style: K.box(x + a * (s - len), y + b * (s - len), len, len, { borderStyle: "solid", borderColor: color, borderWidth: (b ? 0 : t) + "px " + (a ? t : 0) + "px " + (b ? t : 0) + "px " + (a ? 0 : t) + "px", borderRadius: a ? (b ? "0 0 " + len * 0.35 + "px 0" : "0 " + len * 0.35 + "px 0 0") : b ? "0 0 0 " + len * 0.35 + "px" : len * 0.35 + "px 0 0 0" }) }, K.stage)); }
// The code to scan in the place of the one in the screenshot, with the corners of a camera around it. s: the side of the white plate.
function scan(K, cx, cy, s, t, { g = s * 0.055, len = s * 0.2, r } = {}) { K.qrCode(cx - s / 2, cy - s / 2, s, r); corners(K, cx - s / 2 - g, cy - s / 2 - g, s + 2 * g, len, t, K.IRIS); }
// The side of that plate in points: the apps leave 7 % around the code.
const plateOf = (qr) => (qr[2] / 0.86) * 1.03;
// The top of a browser, so that it is clear where the code goes.
function browserPage(K, x, y, w, h, k) { const p = K.el("div.abs", { style: K.box(x, y, w, h, { background: "#fff", borderRadius: 13 * k + "px", overflow: "hidden" }) }, K.stage); K.el("div.abs", { style: K.box(0, 0, w / k, 62, { background: "#e4e6ee", display: "flex", alignItems: "center", gap: "14px", padding: "0 18px", color: "#55575f", transformOrigin: "0 0", transform: "scale(" + k + ")" }) }, p, K.ico("f", "arrow_left", 21) + K.ico("f", "arrow_clockwise", 21) + "<div style='flex:1;height:38px;border-radius:19px;background:#fff;display:flex;align-items:center;gap:9px;padding:0 16px;font:400 18px/1 var(--win);color:#1b1b1b'>" + K.ico("f", "lock_closed_filled_16", 15) + "stay.example.com</div>"); return p; }
const searchField = (K, text, font) => K.win ? "<div style='display:flex;align-items:center;height:100%;padding:0 18px 0 20px;gap:17px;font-family:" + font + ";color:#1b1b1b;box-shadow:inset 0 -4px 0 var(--iris)'><span class='fit' style='font-size:29px;line-height:40px;white-space:nowrap;min-width:0'>" + K.esc(text) + "</span><i style='width:2px;height:34px;background:#1b1b1b;margin-left:-14px;flex:none'></i><i style='flex:1'></i>" + K.ico("f", "dismiss", 24) + K.ico("f", "search", 27) + "</div>" : "<div style='display:flex;align-items:center;height:100%;padding:0 22px;gap:14px;font-family:" + font + "'>" + (K.onDroid ? "<span style='color:#50525f;display:flex'>" + K.ico("m", "search", 31) + "</span>" : K.sym("magnifyingglass", 26, "#8a8a8e")) + "<span class='fit' style='font-size:30px;font-weight:500;line-height:40px;white-space:nowrap;min-width:0'>" + K.esc(text) + "</span><i style='width:3px;height:34px;background:var(--iris);margin-left:-9px;flex:none'></i></div>";
const twoHits = (K, font) => ["owner", "driver"].map((id, i) => "<div style='position:absolute;left:0;right:0;top:" + i * 50 + "%;height:50%'>" + K.row(K.T.items[id].replace("\n", " "), id === "owner" ? "phone" : "work", K.ago("day", 1), font) + "</div>").join("") + "<i style='position:absolute;left:80px;right:18px;top:50%;height:1px;background:#d5d5da'></i>";
// The other devices of the group, below each other or side by side.
const deviceRows = (K, font, columns = false) => ["mac", "work", "phone", "tablet"].filter((d) => d !== K.self).map((d, i) => "<div style='position:absolute;" + (columns ? "top:0;bottom:0;left:" + i * 33.333 + "%;width:33.333%" : "left:0;right:0;top:" + i * 33.333 + "%;height:33.333%") + ";display:flex;align-items:center;gap:15px;padding:0 20px;font-family:" + font + "'>" + badge(K.deviceIcon(d, 24), 50, 12) + "<div style='min-width:0;flex:1'><b class='cut fit' style='display:block;font-size:21px;font-weight:600;line-height:27px'>" + K.esc(K.names[d]) + "</b><span class='fit' style='display:flex;align-items:center;gap:7px;font-size:15px;line-height:20px;color:#6a6b72;white-space:nowrap'><i class='dot' style='width:9px;height:9px'></i>" + K.esc(columns ? K.words.apple.linked : K.words.apple.sameNetwork) + "</span></div></div>" + (i ? "<i style='position:absolute;background:#d5d5da;" + (columns ? "top:18px;bottom:18px;left:" + i * 33.333 + "%;width:1px" : "left:85px;right:20px;top:" + i * 33.333 + "%;height:1px") + "'></i>" : "")).join("");
// The same on Android, as they stand there: by name, in a round field with the green dot on it.
const droidDevices = (K, font) => ["mac", "work", "phone", "tablet"].filter((d) => d !== K.self).map((d) => [K.names[d], d]).sort(([a], [b]) => (a.toLowerCase() < b.toLowerCase() ? -1 : 1)).map(([name, d], i) => "<div style='position:absolute;left:0;right:0;top:" + i * 33.333 + "%;height:33.333%;display:flex;align-items:center;gap:15px;padding:0 20px;font-family:" + font + "'><div style='position:relative;width:48px;height:48px;border-radius:50%;background:#dce2f9;color:#404659;display:flex;align-items:center;justify-content:center;flex:none'>" + K.deviceIcon(d, 23) + "<i style='position:absolute;right:0;bottom:0;width:11px;height:11px;border-radius:50%;background:var(--online);box-shadow:0 0 0 3px #fff'></i></div><div style='min-width:0;flex:1'><b class='cut fit' style='display:block;font-size:20px;font-weight:600;line-height:26px'>" + K.esc(name) + "</b><span class='fit' style='display:block;font-size:15px;line-height:20px;color:#16774a;white-space:nowrap'>" + K.esc(K.words.android.connected_same_network) + "</span></div></div>" + (i ? "<i style='position:absolute;background:#d5d5da;left:83px;right:20px;top:" + i * 33.333 + "%;height:1px'></i>" : "")).join("");
// The notice after sending something, with the button that takes it back.
const sentNotice = (K) => (K.onDroid ? "<div style='display:flex;align-items:center;gap:14px;height:100%;padding:0 22px;color:#f1f0f7;font:400 17px/1.2 var(--android)'><span class='fit cut' style='flex:1'>" + K.esc(K.words.android.sent_to_devices.replace("%d", "3")) + "</span><b style='font-weight:700;color:#b0c6ff;font-size:19px;white-space:nowrap'>" + K.esc(K.words.android.take_back_short) + "</b></div>"
  : "<div style='display:flex;align-items:center;gap:10px;height:100%;padding:0 12px 0 20px;font:600 17px/1.2 var(--apple)'>" + K.sym("paperplane.fill", 21, "var(--iris)") + "<span class='fit cut' style='flex:1'>" + K.esc(K.words.apple.sent) + "</span><span style='height:42px;border-radius:21px;background:var(--iris);color:#fff;display:flex;align-items:center;padding:0 18px;font-size:18px;white-space:nowrap'>" + K.esc(K.words.apple.takeBack) + "</span></div>");
// The row with the filters in the history along the bottom of a computer, which begins at x, y, k units per point. A word goes away that is cut by an edge of
// something that stands over it or has less than 7 points to it, and so does a folder that is cut by the words about the connection, the fifth from the right.
function tidy(K, x, y, k, edges, f) { const { words = [], color = [] } = K.place(f).strip || {}; words.forEach(([a, z], i) => { if (edges.some((e) => e > x + (a - 7) * k && e < x + (z + 7) * k) || (K.win && i === words.length - 6 && words[i + 1][0] - z < 14)) K.el("div.abs", { style: K.box(x + (a - 3) * k, y + 16 * k, (z - a + 6) * k, 31 * k, { background: "rgb(" + color.join() + ")" }) }, K.stage); }); }
function clips(K, list, line, k) { const [UW] = K.size(); for (const x of list) { const at = (x - K.n) * UW; if (at > -160 * k && at < UW + 160 * k) K.clip(at, line, k); } }

// ---------------------------------------------------------------- upright: iPhone, iPad, Android phone
function tall(K) {
  const { what, T, words, C } = K, droid = K.onDroid, isPad = K.store.device === "ipad", kind = K.store.device, frame = K.FRAME[kind];
  const G = isPad ? { UW: 1720, M: 104, y: 112, h: 482, sub: 72, gap: 26, one: true, line: 912, top: 1100, k: 1.86, pop: 62, clip: 0.86, branch: 1290, named: 88, nameY: 78 }
    : droid ? { UW: 1320, M: 84, y: 88, h: 350, sub: 60, gap: 22, line: 806, top: 980, k: 2.74, pop: 38, clip: 0.78, branch: 985, named: 66, nameY: 60 }
    : { UW: 1320, M: 84, y: 128, h: 466, sub: 72, gap: 30, line: 1010, top: 1216, k: 2.5, pop: 38, clip: 0.86, branch: 985, named: 82, nameY: 84 };
  K.floor(G.UW);
  const [UW, UH] = K.size(), { M, line, top, k } = G, left = M + frame.b * k, font = droid ? "var(--android)" : "var(--apple)", place = K.place(), runs = place.runs || [], wide1 = UW - 2 * G.pop;
  K.head({ x: M, y: G.y, w: UW - 2 * M, h: G.h, sub: G.sub, gap: G.gap, one: G.one, named: K.n ? 0 : G.named, nameY: G.nameY });
  const main = K.last ? [[-20, line], [G.branch, line], [G.branch, top + 40]] : [[-20, line], [UW + 20, line]], branch = (x = G.branch, to = top + 40) => { if (!K.last) K.track([[-20, line], [x, line], [x, to]]); };
  // A piece of the list, given in points of the screen, drawn larger over the place where it is.
  const over = (y0, y1, html, grow, at = { top, k }, r = 60) => K.pop(G.pop, at.top + y0 * at.k, wide1, (y1 - y0) * at.k, grow, html, { r });
  // On the iPhone and the iPad the last row goes away when the lower edge of the picture would cut it.
  const ending = (screen, s) => { const end = (UH - screen.y) / s, all = place.lines || [], from = all.filter((v) => v < end).pop(), to = all.find((v) => v >= end); if (from && !(to - end < 12)) screen.hide(24, from + 1, frame.w - 48, end - from + 4, place.card); };
  const list = runs.find(([a, b]) => (droid ? a > 208 : what === "search" ? a > 150 && b - a > 90 : a > 290)) || [346, 800], rowH = droid ? 76 : 73;

  if (what === "here") {
    // On Android the screen is so large that it ends between two rows of its list, and what is enlarged covers the heading and all of the first row.
    const s = droid ? K.sized(place, k, (v) => (UH - top) / v) : k;
    K.track(main); branch();
    const screen = K.device(kind, droid ? (UW - frame.w * s) / 2 : left, top, s);
    // The heading over the first row on the iPhone would look out above it, and on the iPad the edge of the picture would cut the words in the field for the search.
    if (isPad) screen.hide(812, 42, 120, 23, place.field); else if (!droid) screen.hide(24, list[0] - 46, 300, 14);
    over(list[0] - 36, droid ? list[1] + 4 : list[0] + rowH, K.rowOf("meet", font), isPad ? 2.9 : droid ? 3.2 : 3.3, { top, k: s }, isPad ? 52 : 60);
  }
  if (what === "photo") {
    const [bx, by, bw, bh] = place.box, u = place.unit, h = bh / u, pc = place.windows, s = isPad ? 2.6 : 2.3, bottom = UH - (droid ? 150 : 190), under = pc ? 48 * s : 0, y = bottom - under - h * s;
    // The photo stands on the left, over the card with it, and the card next to it is in the picture as a whole: the picture ends before the words of the one after that, at 827.6
    // points on Windows and at 812 on the Mac. 413 is the middle of the card with the photo on Windows. On the Mac the photo ends at 540, 5 points before the next card.
    const off = UW - (pc ? 827.6 : 812) * s, mid = pc ? off + 413 * s : (G.pop + off + 540 * s) / 2, w = 2 * (mid - G.pop), ph = pc ? 860 : isPad ? 985 : 1120, py = bottom - under - (pc ? 14 * s - 34 : 8 * s) - ph;
    K.track(main); branch(mid, py + 60);
    // The screen of the computer goes on to both sides. Its wallpaper is the floor.
    K.piece(K.file, [bx, by, bw, bh], off, y, s / u);
    if (pc) K.piece(K.file, [bx, by + bh, bw, 48 * u], off, bottom - under, s / u);
    K.el("div.abs", { style: K.box(-60, bottom, UW + 120, 13 * s, { background: "#17181b" }) }, K.stage);
    if (!pc) K.el("div.abs", { style: K.box(-60, bottom + 13 * s, UW + 120, 15 * s, { background: "#c4c3bd" }) }, K.stage);
    // What is left of the first card and of the field for the search on the other side of the photo has no words, and on Windows the label in the yellow card does not look in.
    const x0 = -off / s, x1 = G.pop / s + 1, rest = pc ? [[230, 20, 48, 21], [230, 64, 39, 260], [825.4, 282, 4, 38, [242, 183, 5]]] : [[x0, 21, x1, 23, place.strip.field], [x0, 68, x1, 254]];
    tidy(K, off, y, s, [mid - w / 2, mid + w / 2, mid + w / 2 + 24, UW - 34, UW]);
    for (const [a, b, c, d, color = [255, 255, 255]] of rest) K.el("div.abs", { style: K.box(off + a * s, y + b * s, c * s, d * s, { background: "rgb(" + color.join() + ")" }) }, K.stage);
    K.el("div.abs.own", { style: K.box(0, y, mid - w / 2, UH - y) }, K.stage);
    K.pop(mid - w / 2, py, w, ph, w / 242, photoCard(K), { r: pc ? 34 : 17.5 * w / 242, cls: pc ? ".win" : "" });
  }
  if (what === "code") {
    const [bx, by, bw, bh] = place.box, w = wide1, s = w / bw, y = UH - bh * s - 130;
    K.track(main); branch(1010, y + 40);
    browserPage(K, M, top, UW - 2 * M, y - top - 110, 2.4);
    digits(K, M + 64, top + 226, UW - 2 * M - 128, 24);
    K.piece(K.file, [bx, by, bw, bh], G.pop, y, s, { r: 34, line: 3 });
    press(K, place.button, G.pop, y, s * place.unit, 6.4);
  }
  if (what === "search") {
    K.track(main); branch();
    const screen = K.device(kind, droid ? (UW - frame.w * k) / 2 : left, top, k);
    // On the iPad the real field goes on to the right of the larger one, without its words.
    if (isPad) screen.hide(773, 42, 120, 23, place.field);
    const end = droid ? (runs.filter(([a]) => a > 205)[1] || [0, list[1] + 84])[1] : list[1], bar = droid ? runs.find(([a, b]) => a > 80 && b - a < 70) || [110, 164] : isPad ? null : runs.find(([a, b]) => a > list[1] + 60 && b - a < 64) || [548, 588];
    if (isPad) K.pop(G.pop, top + (list[0] - 6) * k, wide1, 430, 3.1, twoHits(K, font), { r: 56 });
    else over(list[0] - 5, end + 5, twoHits(K, font), 2.9);
    // In German as wide as the date and the name of the app on the left of it allow.
    const fw = K.lang === "de" ? 1190 : 1020;
    if (isPad) K.pop(UW - 62 - fw, top + 57 * k - 100, fw, 200, 3.4, searchField(K, T.search, font), { r: 100 });
    else { const c = (bar[0] + bar[1]) / 2; K.pop(G.pop, top + c * k - 100, wide1, 200, 3.4, searchField(K, T.search, font), { r: 100 }); }
  }
  if (what === "folders") {
    // The track goes into the folder from the side, with a color on it, and the screen makes room for that. The one of Android is in the picture with its whole width.
    const x = isPad ? 470 : 400, small = isPad ? 1.6 : droid ? K.sized(place, (UW - x - 40) / (frame.w + 2 * frame.b), (v) => (UH - top) / v) : 2.1, folder = (place.yellow || [0, 480])[1] - (droid ? 63 : 73), y = top + folder * small, mid = isPad ? 238 : 205, w = isPad ? 370 : 326, h = w * 1.07;
    K.track(main); if (!K.last) K.track([[-20, line], [mid, line], [mid, y], [x + 60, y]]);
    const screen = K.device(kind, x + frame.b * small, top, small);
    if (kind === "iphone") ending(screen, small);
    K.pop(mid - w / 2, Math.min(y - 200, top + (y - top) * 0.55) - h / 2, w, h, w / 242, colorCard(K), { r: w * 0.07 });
  }
  if (what === "oops") {
    // So small that the notice at the lower edge of the screen is in the picture: the larger one stands exactly over it.
    // The pictures for Google Play are too low for that: there it stands over the fourth row of the list and covers all of it, and the list ends there.
    const notice = 762, rows = droid && place.rows.filter(([a]) => a > 255), low = UH - 272, small = droid ? (low + 6 - top) / rows[3][0] : Math.min(2.1, (UH - 200 - top) / notice), x = (UW - frame.w * small) / 2, at = { top, k: small };
    K.track(main); branch();
    const screen = K.device(kind, x, top, small);
    if (droid) screen.hide(0, rows[3][1] + 2, frame.w, frame.h);
    // On the iPhone the list ends before the row that the notice would cut, the heading over the first one goes away, and so do the rests of a row under the bar at the lower edge.
    else { const to = notice - 100 / small, from = place.lines.filter((v) => v < to - 6).pop() - 1; screen.hide(24, from, 392, to - from + 12, [255, 255, 255]); screen.hide(24, list[0] - 48, 300, 14); screen.hide(24, 863.7, 392, 6, place.foot); }
    over(list[0] - 38, droid ? list[1] + 5 : list[0] + rowH + 1, K.row(T.sent, "phone", K.ago("minute", 0), font), droid ? 3.05 : 2.85, at);
    K.pop(G.pop, droid ? low : top + notice * small - 100, wide1, 200, 3.2, sentNotice(K), droid ? { r: 36, bg: "#2f3036", cls: ".droid" } : { r: 100 });
  }
  if (what === "qr") {
    const qr = place.plate || place.qr || [frame.w / 2, 500, 230], plate = place.plate ? qr[2] + 1 : plateOf(qr), whole = Math.min(k, droid ? (UH - top) / (qr[1] + plate / 2 + 84) : (UH - 96 - top) / (qr[1] + plate * 0.58)); // Android has text under it.
    if (plate * whole > 0.5 * UW) {
      const x = (UW - frame.w * whole) / 2, text = place.plate ? place.under.rows : [], more = text.findIndex((r, i) => i && r[0] - text[i - 1][1] > 14);
      K.track(main); branch(Math.min(G.branch, x + frame.w * whole - 170));
      const screen = K.device(kind, x, top, whole);
      // Under the sentence there would be a clock and the address of the device that these pictures were taken on, cut by the lower edge. Between the plate and the sentence
      // there is less room for the corners.
      if (text.length) screen.hide(40, text[more < 0 ? text.length - 1 : more - 1][1] + 6, frame.w - 80, frame.h, place.under.color);
      scan(K, x + qr[0] * whole, top + qr[1] * whole, plate * whole, place.plate ? 18 : 22, place.plate ? { g: 9 * whole, len: plate * whole * 0.17, r: 11 * whole } : {});
    } else {
      // Where the code is small on the screen, its card is drawn larger. It ends below the picture and covers the small one.
      const s = isPad ? 720 : droid ? 700 : 780, small = isPad ? 1.422 : Math.min(k, 2.3), x = (UW - frame.w * small) / 2, w = isPad ? 900 : wide1 - 120, y = isPad ? 1284 : UH - s - (droid ? 190 : 210), h = UH - y + 90, pad = isPad ? 60 : 64;
      K.track(main); branch(Math.min(G.branch, x + frame.w * small - 170));
      const screen = K.device(kind, x, top, small);
      // On the iPhone the row that the card would cut goes away.
      if (kind === "iphone") { const to = (y - top) / small, from = place.lines.filter((v) => v < to - 2).pop() - 1; screen.hide(24, from, 392, to - from + 14, [255, 255, 255]); }
      if (isPad) ending(screen, small);
      K.pop((UW - w) / 2, y, w, h, 1, "<div style='position:absolute;left:0;right:0;top:" + (pad + s + (isPad ? 82 : 62)) + "px;text-align:center;font:400 42px/54px " + font + ";color:#8a8a8e'>" + K.esc(words.apple.newCode) + "</div>", { r: 64 });
      scan(K, UW / 2, y + pad + s / 2, s, 22);
    }
  }
  if (what === "secret") {
    // The clip is the subject: closed, on its way into the device.
    // On Android the devices are the three rows after the card about the phone itself. How high each of them is depends on the language, and a card about Bluetooth comes after them.
    const at = droid ? runs.filter(([a, b]) => b - a > 60).slice(1, 4) : [runs.slice().sort((a, b) => b[1] - b[0] - a[1] + a[0])[0]], end = at.length ? at[at.length - 1][1] + 6 : 700;
    const S = droid ? { c: 0.98, cy: line + 262, top: 1290 } : { c: 1.3, cy: line + 334, top: 1636 }, small = Math.min(k, (UH - (droid ? 46 : 40) - S.top) / end), x = (UW - frame.w * small) / 2;
    K.track([[-20, line], [UW / 2, line], [UW / 2, S.top + 40]]);
    const screen = K.device(kind, x, S.top, small);
    // On Android the devices stand under a card about the phone itself. What is enlarged begins right below that and covers their heading, and the list ends with them.
    const card = droid && runs.filter(([a, b]) => b < at[0][0] && b - a > 110).pop();
    if (droid) screen.hide(0, end, frame.w, frame.h);
    if (at.length) over(card ? card[1] + 8 : at[0][0] - 6, end, droid ? droidDevices(K, font) : deviceRows(K, font), droid ? 2.35 : 2.9, { top: S.top, k: small });
    K.sealed(UW / 2, S.cy, S.c);
  }
  clips(K, isPad ? [0.35, 2, 4] : droid ? [0.32, 2, 2.45, 5, 5.42, 6] : [0.32, 2, 4, 4.4, 5], line, G.clip);
}

// ---------------------------------------------------------------- tablets on their side: the claim on one line, the screen under it
function tablet(K) {
  const { what, T, words, C } = K, kind = K.store.device, frame = K.FRAME[kind], font = "var(--android)";
  K.floor(1920);
  const [UW, UH] = K.size(), M = 96, line = 424, top = 546, k = 1.27, left = (UW - frame.w * k) / 2, place = K.place(), runs = place.runs || [], list = runs.find(([a]) => a > 205) || [262, 338], band = { band: 84, r: 120 };
  K.head({ x: M, y: 50, w: UW - 2 * M, h: 190, sub: 50, gap: 14, one: true, flat: true, cap: 150, named: K.n ? 0 : 50, nameY: 48 });
  const main = K.last ? [[-20, line], [1500, line], [1500, top + 40]] : [[-20, line], [UW + 20, line]];
  K.track(main, band); if (!K.last && what !== "folders") K.track([[-20, line], [1500, line], [1500, top + 40]], band);
  const over = (y0, y1, html, grow) => K.pop(left - 60, top + y0 * k, frame.w * k + 120, (y1 - y0) * k, grow, html, { r: 44 });
  if (what === "here") { K.device(kind, left, top, k); over(list[0] - 36, list[1] + 6, K.rowOf("meet", font), 2.05); }
  if (what === "search") { K.device(kind, left, top, k); const bar = runs.find(([a, b]) => a > 80 && b - a < 70) || [110, 164], hits = runs.filter(([a]) => a > 205); over(hits[0][0] - 6, hits[1][1] + 5, twoHits(K, font), 1.92); const c = (bar[0] + bar[1]) / 2; K.pop(left - 60, top + c * k - 45, 1000, 90, 1.7, searchField(K, T.search, font), { r: 45 }); }
  if (what === "folders") {
    const x = 420, small = K.sized(place, 1.1, (v) => (UH - top) / v), y = top + ((place.yellow || [0, 400])[1] - 63) * small, mid = 210, w = 270, h = w * 1.07;
    K.track([[-20, line], [mid, line], [mid, y], [x + 60, y]], band);
    K.device(kind, x + frame.b * small, top, small);
    K.pop(mid - w / 2, Math.min(y - h - 40, top - 30), w, h, w / 242, colorCard(K), { r: 20 });
  }
  if (what === "qr") {
    // The code is small there, so its card is drawn larger. It ends below the picture and covers the small one.
    const s = 368, w = 620, y = top + 52;
    K.device(kind, left, top, k);
    K.pop((UW - w) / 2, y, w, UH - y + 60, 1, "", { r: 48, bg: "#eeedf4" });
    scan(K, UW / 2, y + 50 + s / 2, s, 15);
  }
  clips(K, [0.8, 1, 1.82, 3], line, 0.52);
}

// ---------------------------------------------------------------- computers
function wide(K) {
  const { what, T, words, C } = K, win = K.isWindows;
  K.floor(1920);
  const [UW, UH] = K.size(), G = win ? { y: 68, h: 292, sub: 47, gap: 18, line: 542, clip: 0.5, named: 52, nameY: 52, band: 72 } : { y: 84, h: 330, sub: 52, gap: 22, line: 614, clip: 0.54, named: 58, nameY: 62, band: 80 };
  const M = 92, { line } = G, place = K.place(), [bx, by, bw, bh] = place.box, u = place.unit, band = { band: G.band, r: 116 }, face = win ? "var(--win)" : "var(--apple)";
  const say = (w, subW = w) => K.head({ x: M, y: G.y, w, h: G.h, sub: G.sub, gap: G.gap, one: true, subW, limit: line - G.band / 2 - (win ? 26 : 32), named: K.n ? 0 : G.named, nameY: G.nameY }), through = () => K.track([[-20, line], [UW + 20, line]], band);
  // The window out of the screenshot, k units per point, with its upper left corner at x, y.
  const show = (x, y, k, r = win ? 8 : 14) => K.piece(K.file, place.box, x, y, k / u, { r: r * k, line: 2 });
  // The row of cards at the lower edge. On Windows it is so large that it ends below the picture, above the small labels at the foot of the cards.
  // edges: where something begins or ends that stands over the row with the filters.
  const showBar = (edges = []) => { const k = Math.max(win ? 1.5 : 1.45, UW / (bw / u)), y = win ? 642 : UH - (bh / u) * k; K.piece(K.file, [bx, by, bw, bh], 0, y, k / u); tidy(K, 0, y, k, edges); return { y, k }; };

  if (what === "here") {
    // The note on the other device, with the line that is copied, the way to this one, and the history with it at the top.
    const k = win ? 2 : 2.1, w = (bw / u) * k, x = UW - M + 8 - w, row = place.row || [145, 195], at = line - ((row[0] + row[1]) / 2) * k, end = (UH - at) / k, half = (place.text || []).find(([a, z]) => a < end + 2 && z > end - 7.5), y = half ? at - (half[1] + 7.5 - end) * k : at, phone = K.there === "iphone";
    const h = say(x - 100 - M), nx = phone ? 150 : M, ny = Math.max(win ? 600 : 700, h.bottom + 60), nw = phone ? 640 : 830, from = phone ? 74 : 60;
    const note = (pad) => "<div style='position:absolute;left:" + pad + "px;right:" + (pad - 10) + "px;top:" + from + "px;font-family:var(--apple);color:#1d1d1f'><div class='fit' style='font-size:30px;font-weight:700;line-height:38px;letter-spacing:-0.4px;white-space:nowrap;margin-bottom:12px'>" + K.esc(T.items.plan) + "</div>" + [T.items.meet, T.items.shopping, T.items.thanks].map((t, i) => "<div" + (i ? " class='whole'" : "") + " style='margin-bottom:9px'><span" + (i ? "" : " class='fit'") + " style='display:block;max-width:100%;font-size:26px;line-height:36px;letter-spacing:-0.3px;" + (i ? "" : "width:max-content;white-space:nowrap;overflow:hidden;background:#4c5bf5;color:#fff;font-weight:600;padding:0 4px;margin-left:-4px") + "'>" + K.esc(t) + "</span></div>").join("") + "</div>";
    const s = phone ? 1.62 : 1.72, selY = ny + (from + 68) * s, bend = x - 130;
    K.track([[nx + nw * 0.6, selY], [bend, selY], [bend, line], [UW + 20, line]], band);
    if (phone) { K.el("div.abs", { style: K.box(nx - 18, ny - 18, nw + 36, 1400, { borderRadius: "110px", background: "#17181b" }) }, K.stage); K.pop(nx, ny, nw, 1364, s, note(30) + "<i style='position:absolute;left:50%;top:14px;width:122px;height:36px;margin-left:-61px;border-radius:18px;background:#000'></i>", { r: 92 }); }
    else K.pop(nx, ny, nw, 700, s, "<div class='lights' style='position:absolute;left:18px;top:18px'><i style='background:#ff5f57'></i><i style='background:#febc2e'></i><i style='background:#28c840'></i></div>" + note(36), { r: 26 });
    show(x, y, k);
    // On the Mac the row goes away that the lower edge would cut.
    const low = !win && place.list.find(([a, z]) => a - 6 < (UH - y) / k && z + 8 > (UH - y) / k);
    if (low) K.el("div.abs", { style: K.box(x + 3, y + (low[0] - 9) * k, w - 6, UH, { background: "rgb(" + place.back.join() + ")" }) }, K.stage);
    K.pop(x - 80, y + (row[0] - 25) * k, w + 80 + 54, (row[1] - row[0] + 28) * k, win ? 2 : 2.1, K.rowOf("meet", face), { r: win ? 24 : 40 });
    K.clip(bend, (selY + line) / 2 + 8, G.clip);
  }
  if (what === "photo") {
    const w = win ? 560 : 640, h = w * 1.07, x = win ? 1190 : 1155;
    say(UW - 2 * M, x - M - 44); through();
    const { y, k } = showBar([x, x + w]);
    // On Windows the fifth card, which begins at 1079.9 points, would be cut by the photo and by the edge of the picture. So the row ends with the fourth. On the Mac it ends with the
    // third, at 787 points, and the photo stands in the place of the fourth.
    K.el("div.abs", { style: K.box((win ? 1071 : 793) * k, y + 57 * k, UW, UH, { background: "rgb(" + place.strip.color.join() + ")" }) }, K.stage);
    K.pop(x, UH - h - 44, w, h, w / 242, photoCard(K), { r: win ? 20 : 44, cls: win ? ".win" : "" });
  }
  if (what === "code") {
    // The notice ends above the digits, whatever its height is, so that all six can be seen.
    const w = 900, s = w / bw, x = UW - 105 - w, y = 812 - bh * s;
    say(x - 50 - M); through();
    browserPage(K, M, 650, 1240, 640, 1.7).style.boxShadow = "0 0 0 2px rgba(16,17,20,0.18)";
    digits(K, M + 70, 838, 1100, 24);
    K.piece(K.file, place.box, x, y, s, { r: 8 * (w / (bw / u)), line: 3 });
    press(K, place.button, x, y, s * u, 4.8);
  }
  if (what === "table") {
    const k = win ? 2.65 : 2.85, w = (bw / u) * k, h = (bh / u) * k, x = UW - M + 10 - w, y = Math.min(UH - 70 - h, line - 170), cells = T.items.row.split("\t"), size = 27, fx = M, fw = x - 70 - M;
    say(x - 80 - M); through();
    // The row of the table, cut into its cells, on the way into the list. Two of them already are in the form.
    const len = cells.map((c) => 60 + [...c].reduce((a, ch) => a + (ch.charCodeAt(0) > 0x2e80 ? 1 : 0.58), 0) * size), all = len.reduce((a, b) => a + b, 0) + 3 * 16, q = Math.min(1, fw / all);
    let cx = fx; cells.forEach((c, i) => { K.el("div.abs", { text: c, style: K.box(cx, line - 44, len[i] * q, 88, { background: "#fff", borderRadius: "10px", boxShadow: "0 0 0 3px rgba(16,17,20,0.16)", display: "flex", alignItems: "center", justifyContent: "center", font: "500 " + size * q + "px/1 var(--apple)", color: "#1d1d1f", whiteSpace: "nowrap" }) }, K.stage); cx += len[i] * q + 16 * q; });
    const fy = line + 104;
    K.el("div.abs", { style: K.box(fx, fy, fw, 900, { background: "#fff", borderRadius: "14px" }) }, K.stage);
    C.form.forEach((t, i) => { const y1 = fy + 36 + i * 138; K.el("div.abs", { text: t, style: K.box(fx + 44, y1, fw - 88, 34, { font: "400 25px/34px " + face, color: "#55565c", whiteSpace: "nowrap" }) }, K.stage); K.el("div.abs", { style: K.box(fx + 44, y1 + 40, fw - 88, 74, { borderRadius: "10px", boxShadow: "inset 0 0 0 " + (i === 2 ? "5px #4c5bf5" : "3px #c3c5cc"), display: "flex", alignItems: "center", padding: "0 24px", font: "400 32px/1 " + face, color: "#1b1b1b", whiteSpace: "nowrap" }) }, K.stage, i < 2 ? K.esc(cells[i]) : "<i style='width:3px;height:40px;background:#1b1b1b'></i>"); });
    show(x, y, k);
  }
  if (what === "search") {
    const cw = win ? 540 : 600, ch = cw * 1.07, cx = win ? UW - 124 - cw : UW - M - cw + 20, fw = 860;
    say(UW - 2 * M, cx - M - 44); through();
    const { y, k } = showBar([26 * 1.5 - 12 + fw, cx, cx + cw]), fh = win ? 92 : 86;
    K.pop(26 * k - 12, y + 4, fw, fh, fh / 62, searchField(K, T.search, face), { r: win ? 12 : 28 });
    // On the Mac without the time: the small card says that in the words of the system.
    K.pop(cx, UH - ch - 50, cw, ch, cw / 242, cardHead(K, phoneIcon(K), K.names.phone, win && K.ago("day", 1)) + "<div style='position:absolute;left:14px;right:10px;top:60px;font-size:19px;font-weight:500;line-height:27px;letter-spacing:-0.2px;white-space:pre-line'>" + K.esc(T.items.owner) + "</div>", { r: win ? 20 : 44, cls: win ? ".win" : "" });
  }
  if (what === "folders") {
    say(1020, 1010 - M - 40); through(); showBar();
    const pw = 500, ph = win ? 138 : 156, count = K.plan.items.filter((i) => i.folder === "colors").length, w = win ? 220 : 250;
    K.pop(UW - M - pw, line - ph / 2, pw, ph, ph / 62, "<div style='display:flex;align-items:center;justify-content:center;gap:13px;height:100%;padding:0 18px;color:var(--iris);font-family:" + face + "'>" + (win ? K.ico("f", "folder_solid", 32) : K.sym("folder.fill", 31)) + "<b class='fit cut' style='font-size:27px;font-weight:600;line-height:36px'>" + K.esc(T.folders.colors) + "</b><span style='font-size:23px;opacity:.6'>" + count + "</span></div>", { r: win ? 14 : ph / 2 });
    K.pop(1010, line - w * (win ? 0.535 : 0.64), w, w * 1.07, w / 242, colorCard(K), { r: win ? 9 : 19, cls: win ? ".win" : "" });
  }
  if (what === "qr") {
    // Only the part of the window with the code: as wide as the code stands in the middle of it. The address of the computer in the network, under the code,
    // is not shown. On Windows the sentence under the code is the last thing in the picture: how long it is depends on the language, and with it how large the window is.
    const qr = place.qr, col = 2 * (qr[0] - bx / u) - 4, top = win ? 48 : 88, text = win ? place.under.rows : [], more = text.findIndex((r, i) => i && r[0] - text[i - 1][1] > 10), end = win && text[more < 0 ? text.length - 1 : more - 1][1];
    const k = win ? Math.min(2.6, (UH - 40 - top) / end) : 2.75, w = col * k, x = UW - 150 - w, hide = (a, z, color) => K.el("div.abs", { style: K.box(x + 20 * k, top + a * k, w - 40 * k, (z - a) * k, { background: "rgb(" + color.join() + ")" }) }, K.stage);
    say(x - 90 - M); through();
    K.piece(K.file, [bx, by, col * u, bh], x, top, k / u, { r: (win ? 8 : 14) * k });
    if (win) hide(end + 4, bh / u, place.under.color); else if (place.address) hide(place.address.rows[0] - 3, place.address.rows[1] + 3, place.address.color);
    // The plate on Windows is measured, 16 points round, and there is less room for the corners between it and the words.
    const [px, py, side] = win ? [place.plate[0], place.plate[1], place.plate[2] + 2] : [qr[0], qr[1], plateOf(qr)];
    scan(K, x + (px - bx / u) * k, top + (py - by / u) * k, side * k, win ? 12 : 16, win ? { g: 22, len: side * k * 0.17, r: 17 * k } : {});
  }
  if (what === "secret") {
    // The clip is the subject: closed, on its way into the device.
    // On Windows the window begins so low that its own cards, with the details of this computer, stay behind the devices and below the picture: they begin 176 points
    // under its upper edge.
    const k = win ? 1.7 : 1.6, y = win ? UH - 176 * k : 836, w = (bw / u) * k, x = (UW - w) / 2;
    say(UW - 2 * M, 1330 - 150 - M - 44);
    K.track([[-20, line], [1640, line], [1640, y + 60]], band);
    show(x, y, k);
    // The page in the list on the left that would look out under the devices.
    if (win) K.el("div.abs", { style: K.box(x + 6 * k, y + 138 * k, 222 * k, 36 * k, { background: "rgb(" + place.pages.join() + ")" }) }, K.stage);
    // On the Mac what is left of the two halves of the window under the devices has no words.
    else for (const [a, b, color] of [[2, 229, place.side], [234, bw / u - 236, place.main]]) K.el("div.abs", { style: K.box(x + a * k, y + 200 * k, b * k, 60 * k, { background: "rgb(" + color.join() + ")" }) }, K.stage);
    K.pop(x - 60, y + (win ? 66 : 158), w + 120, win ? 192 : 184, win ? 2.25 : 2.2, deviceRows(K, face, true), { r: win ? 20 : 44 });
    K.sealed(1330, line, win ? 0.92 : 1);
  }
  clips(K, win ? [2, 3, 4, 6] : [2, 3, 5], line, G.clip);
}

// ---------------------------------------------------------------- the graphic at the top of Google Play, 1024 by 500
function feature(K) {
  const { T, words, C } = K, kind = "android", line = 384;
  K.floor(1024);
  // The first row stands on the track, without its heading, and the screen ends between two rows.
  const place = K.place(), list = place.runs.find(([a]) => a > 208), mid = (list[0] + list[1]) / 2, k = K.sized(place, 0.96, (v) => (500 - line) / v + mid), x = 596, top = line - mid * k;
  K.brand(56, 50, 66);
  K.claim(C.linePaste || C.line, { x: 54, y: 146, w: 470, cap: 74 });
  K.track([[-20, line], [1044, line]], { band: 46 });
  K.device(kind, x, top, k).hide(0, 192, 300, list[0] - 193);
  const high = Math.max(96, (list[1] - list[0] + 10) * k); K.pop(540, line - high / 2, 452, high, 1.2, K.rowOf("meet", "var(--android)"), { r: 24 });
  K.clip(330, line, 0.36);
}

// ---------------------------------------------------------------- the banner of the README and the picture GitHub shows for links
function banner(K) {
  const { C, what } = K, social = what === "social", kind = "android", row = "windows/bar";
  K.floor(1600);
  const [UW, UH] = K.size(), bar = K.place(row), u = bar.unit, [bx, by, bw, bh] = bar.box, k = 1.32, y = UH - (social ? 280 : 232), M = 92;
  K.brand(M, social ? 78 : 54, social ? 104 : 84);
  K.claim(C.linePaste || C.line, { x: M - 3, y: social ? 224 : 162, w: 760, cap: social ? 118 : 88 });
  // From the phone into the row of cards on the computer. The phone ends between two rows of its list, and the fourth card begins behind it, so that it cuts no words.
  const pk = social ? 1.15 : 1.06, px = social ? 1084 : 1080, cx = social ? 960 : 925, rows = K.place("android/history").rows.filter(([a]) => a > 255), n = social ? 3 : 2, top = UH - ((rows[n][1] + rows[n + 1][0]) / 2) * pk, ry = social ? 260 : 212;
  K.track([[px + 40, ry], [cx, ry], [cx, y + 60]], { band: 56, r: 84 });
  // The row stands one card further, as if somebody had scrolled it: the newest item came to this computer from somewhere else than to the phone, while the others say the same on
  // both. 263.3 points are one card, and the frame around the first one ends before 281. Right of the phone nothing of the row above the cards is left.
  const from = 281, high = 55, back = "rgb(" + bar.strip.color.join() + ")";
  K.el("div.abs", { style: K.box(0, y, UW, UH - y, { background: back }) }, K.stage);
  K.piece(row, [bx + from * u, by + 60 * u, bw - from * u, bh - 60 * u], (from - 263.3) * k, y + 60 * k, k / u);
  K.piece(row, [bx, by, bw, high * u], 0, y, k / u);
  tidy(K, 0, y, k, [px - K.FRAME[kind].b * pk], row);
  K.el("div.abs", { style: K.box(px, y + 2 * k, UW - px, high * k, { background: back }) }, K.stage);
  K.device(kind, px, top, pk, "android/history");
  K.clip(cx, (ry + y) / 2 + 10, social ? 0.46 : 0.4);
}

// ---------------------------------------------------------------- the app on each system, for the website. They stand on a line there.
function site(K) {
  const { what, B } = K, [w, h] = K.store.size.map((v) => v / 2);
  K.floor(w);
  const desk = (color) => K.el("div.abs", { style: K.box(0, 0, w, h, { background: color, borderRadius: "22px 22px 0 0" }) }, K.stage);
  if (what === "phone") { const f = K.FRAME[K.store.device], k = h / (f.h + 2 * f.b); K.device(K.store.device, (w - f.w * k) / 2, f.b * k, k); return; }
  const place = K.place(), [bx, by, bw, bh] = place.box, u = place.unit;
  if (what === "mac") {
    const k = 1.55, clock = new Date(2027, 0, 12, 14, 41).toLocaleString(K.lang, { month: "short", day: "numeric", weekday: "short", hour: "numeric", minute: "2-digit" }).replace(/,/g, "");
    desk(K.IRIS);
    K.el("div.abs", { style: K.box(0, 0, w / k, 26, { transformOrigin: "0 0", transform: "scale(" + k + ")", display: "flex", alignItems: "center", justifyContent: "flex-end", gap: "13px", padding: "2px 16px 0", color: "#fff", font: "500 12.5px/1 var(--apple)", whiteSpace: "nowrap" }) }, K.stage,
      "<i class='ico' style='width:16px;height:16px'>" + B.mono + "</i>" + K.sym("wifi", 14) + K.sym("battery.100percent", 21) + K.sym("switch.2", 14) + "<span>" + K.esc(clock) + "</span>");
    K.piece(K.file, place.box, (w - (bw / u) * k) / 2, 60, k / u, { r: 14 * k });
  }
  if (what === "win") {
    // The lower right corner of the screen, with some air above the window. The taskbar is drawn, like the menu bar of the Mac: the one in the screenshot belongs to a
    // machine for tests, which is muted, shows its time in English and has the icon of Nearclip folded away.
    const size = place.size, k = (h - 40) / ((size[1] - by) / u), now = new Date(2027, 0, 12, 14, 41), date = K.lang === "ko" ? "2027-01-12" : now.toLocaleDateString(K.lang);
    desk(K.INK);
    K.el("div.abs", { style: K.box(0, h - 48 * k, w / k, 48, { transformOrigin: "0 0", transform: "scale(" + k + ")", background: "#eee", borderTop: "1px solid #bcbcbc", display: "flex", alignItems: "center", justifyContent: "flex-end", gap: "11px", padding: "0 16px 1px 0", color: "#1b1b1b", font: "400 12px/16px var(--win)", whiteSpace: "nowrap" }) }, K.stage,
      K.ico("f", "chevron_up", 17) + "<i class='ico' style='width:18px;height:18px;margin:0 6px 0 4px'>" + B.mono + "</i>" + K.ico("f", "wifi_1", 18) + K.ico("f", "speaker_2", 18) + "<span style='text-align:right;margin-left:5px'>" + now.toLocaleTimeString(K.lang, { hour: "numeric", minute: "2-digit" }) + "<br>" + date + "</span>");
    K.piece(K.file, place.box, w - (size[0] - bx) * (k / u), h - (size[1] - by) * (k / u), k / u, { r: 8 * k });
  }
}

// ---------------------------------------------------------------- art without a screen: the Microsoft Store and the first picture of the trailer
function art(K) {
  const { what, C } = K;
  if (what === "thumbnail") {
    // The middle stays free: the store puts its play button there.
    K.floor(1920);
    K.claim(C.linePaste || C.line, { x: 96, y: 92, w: 1500, cap: 176 });
    K.track([[-20, 700], [1500, 700], [1500, 1120]], { band: 112, r: 170 });
    K.clip(1500, 700, 1.15); K.clip(330, 700, 0.62);
    K.brand(100, 886, 104);
  }
  if (what === "box") { K.floor(1080); K.track([[-20, 410], [1100, 410]], { band: 118 }); K.clip(540, 410, 1.42); K.claim(["Nearclip"], { x: 76, y: 772, w: 928, cap: 260 }); }
  if (what === "poster") { K.floor(720); K.track([[-20, 250], [360, 250], [360, 700], [740, 700]], { band: 84, r: 128 }); K.clip(360, 450, 1.02); K.claim(["Nearclip"], { x: 50, y: 838, w: 620, cap: 200 }); }
  if (what === "hero") {
    // No words, and what matters stands in the upper two thirds.
    K.floor(1920);
    K.el("div.abs", { style: K.box(1180, 0, 760, 1080, { background: K.PAPER }) }, K.stage); K.el("div.abs", { style: K.box(0, 820, 1920, 260, { background: K.INK }) }, K.stage);
    K.track([[-20, 390], [1180, 390]], { band: 120 }); K.track([[1180, 390], [1940, 390]], { band: 120, color: K.IRIS }); K.track([[380, 390], [760, 390], [760, 822]], { band: 120, r: 170 }); K.track([[760, 820], [760, 1100]], { band: 120, color: K.IRIS });
    K.clip(1180, 390, 1.5); K.clip(250, 390, 0.86); K.clip(760, 690, 0.86); K.clip(1700, 390, 0.86);
  }
}

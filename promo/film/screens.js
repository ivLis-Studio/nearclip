// The screens the clip visits, rebuilt from the views of the four apps, and the plain windows around them. Every function makes the nodes once
// and gives back handles; film.js moves them in time.
(function () {
  const { el, sym, icon } = F;
  const DEV = { mac: "laptopcomputer", pc: "pc", iphone: "iphone", phone: "smartphone", ipad: "ipad" };
  const DEVW = { mac: "laptop", pc: "desktop", iphone: "phone", phone: "phone", ipad: "phone" };
  const DEVD = { mac: "laptop_mac", pc: "desktop_windows", iphone: "phone_iphone", phone: "smartphone", ipad: "phone_iphone" };
  const box = (x, y, w, h) => ({ left: x + "px", top: y + "px", width: w + "px", height: h + "px" });
  const esc = (s) => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;");

  // ---------------------------------------------------------------- pictures, drawn
  // A receipt on a yellow table, as somebody would photograph it: 3 : 4, a little askew.
  function receipt(R) {
    const mono = "font-family='SF Mono, Menlo, monospace'", kr = "font-family='Apple SD Gothic Neo, sans-serif'";
    let y = 128;
    const rows = R.items.map(([a, b]) => { y += 25; return "<text x='66' y='" + y + "' font-size='13' " + kr + " font-weight='500'>" + esc(a) + "</text><text x='234' y='" + y + "' font-size='13' text-anchor='end' " + mono + ">" + b + "</text>"; }).join("");
    const zig = (() => { let d = ""; for (let i = 0; i <= 20; i++) d += "L" + (250 - i * 10) + " " + (i % 2 ? 352 : 358); return d; })();
    const bars = [2, 1, 3, 1, 1, 2, 3, 1, 2, 1, 1, 3, 2, 1, 2, 3, 1, 1, 2, 1, 3, 2, 1, 1, 2];
    let bx = 86, code = "";
    bars.forEach((w, i) => { if (i % 2 === 0) code += "<rect x='" + bx + "' y='318' width='" + w * 1.7 + "' height='20'/>"; bx += w * 1.7 + 1.2; });
    return "<svg viewBox='0 0 300 400' preserveAspectRatio='xMidYMid slice'><rect width='300' height='400' fill='#f2b705'/>" +
      "<g transform='rotate(-4 150 200)'><path d='M61 -20H261V366" + zig.replace(/L(\d+) (\d+)/g, (m, a, b) => "L" + (+a + 11) + " " + (+b + 9)) + "Z' fill='#c99500'/>" +
      "<path d='M50 -20H250V358" + zig + "Z' fill='#fdfcf8'/><g fill='#26272b'>" +
      "<text x='150' y='52' font-size='15' letter-spacing='2.5' text-anchor='middle' " + kr + " font-weight='700'>" + esc(R.shop) + "</text>" +
      "<text x='150' y='91' font-size='25' letter-spacing='4' text-anchor='middle' " + kr + " font-weight='800'>" + esc(R.title) + "</text>" +
      "<text x='150' y='115' font-size='10.5' text-anchor='middle' " + mono + ">" + R.when + "</text>" +
      "<path d='M66 128H234' stroke='#26272b' stroke-width='1.2' stroke-dasharray='3 3'/>" + rows +
      "<path d='M66 " + (y + 12) + "H234' stroke='#26272b' stroke-width='1.2' stroke-dasharray='3 3'/>" +
      "<text x='66' y='" + (y + 37) + "' font-size='18' " + kr + " font-weight='800'>" + esc(R.sum[0]) + "</text><text x='234' y='" + (y + 37) + "' font-size='18' font-weight='700' text-anchor='end' " + mono + ">" + R.sum[1] + "</text>" +
      code + "</g></g></svg>";
  }
  const ART = {
    house: "<svg viewBox='0 0 220 116' preserveAspectRatio='xMidYMid slice'><rect width='220' height='116' fill='#cfe0d2'/><path d='M0 84H220V116H0z' fill='#7fa58a'/><path d='M66 84V54L108 26L150 54V84z' fill='#fdfcf8'/><path d='M56 58L108 22L160 58L154 65L108 34L62 65z' fill='#b8452e'/><path d='M99 84V62H117V84z' fill='#3b3c42'/><circle cx='186' cy='26' r='11' fill='#f2b705'/></svg>",
    table: "<svg viewBox='0 0 220 116' preserveAspectRatio='xMidYMid slice'><rect width='220' height='116' fill='#e4e7f7'/><rect x='34' y='20' width='152' height='96' fill='#fff'/><rect x='34' y='20' width='152' height='18' fill='#4c5bf5'/><path d='M34 58H186M34 78H186M34 98H186M84 38V116M136 38V116' stroke='#cfd3ea' stroke-width='1.5'/><rect x='42' y='44' width='30' height='7' fill='#9aa0bd'/><rect x='92' y='44' width='34' height='7' fill='#c9cefc'/><rect x='92' y='64' width='24' height='7' fill='#c9cefc'/><rect x='42' y='64' width='24' height='7' fill='#9aa0bd'/><rect x='144' y='84' width='32' height='7' fill='#f2b705'/><rect x='42' y='84' width='30' height='7' fill='#9aa0bd'/></svg>",
    tent: "<svg viewBox='0 0 220 116' preserveAspectRatio='xMidYMid slice'><rect width='220' height='116' fill='#1f3a4d'/><circle cx='172' cy='28' r='12' fill='#f2f1ec'/><path d='M0 92H220V116H0z' fill='#16303f'/><path d='M52 92L104 34L156 92z' fill='#e07a3a'/><path d='M104 34L156 92H128z' fill='#b85a22'/><path d='M104 34L92 92H118z' fill='#2b1a10'/><path d='M26 92L38 58L50 92zM182 92L194 62L206 92z' fill='#2f6b57'/></svg>",
    road: "<svg viewBox='0 0 220 116' preserveAspectRatio='xMidYMid slice'><rect width='220' height='116' fill='#dfe6ee'/><path d='M84 116L104 34H116L136 116z' fill='#3b3c42'/><path d='M110 40V52M110 62V80M110 90V112' stroke='#fff' stroke-width='3'/><path d='M0 34H220' stroke='#b9c4d0' stroke-width='2'/><path d='M30 34L44 10L58 34zM160 34L178 4L196 34z' fill='#8fa1b3'/></svg>",
    wave: "<svg viewBox='0 0 220 116' preserveAspectRatio='xMidYMid slice'><rect width='220' height='116' fill='#2d2e35'/><rect x='46' y='18' width='46' height='98' fill='#b98a58'/><circle cx='69' cy='42' r='10' fill='#1a1b20'/><circle cx='69' cy='78' r='17' fill='#1a1b20'/><path d='M112 40q14 16 0 36M130 28q24 28 0 60M148 18q34 40 0 80' stroke='#f2f1ec' stroke-width='5' fill='none'/></svg>",
  };

  // ---------------------------------------------------------------- macOS
  function menubar(parent, N) {
    const bar = el("div.menubar", {}, parent);
    el("b", { text: N.app }, bar);
    N.menus.forEach((m) => el("span", { text: m }, bar));
    el("i.gap", {}, bar);
    const right = el("div.right", {}, bar);
    icon("brand", "mono", 16, right);
    sym("wifi", 14, "currentColor", right);
    sym("battery.100percent", 21, "currentColor", right);
    sym("switch.2", 14, "currentColor", right);
    el("span", { text: N.clock }, right);
    el("i.notch", {}, parent);
    return bar;
  }
  function lights(parent, live = true) {
    const row = el("div.lights", {}, parent);
    (live ? ["#ff5f57", "#febc2e", "#28c840"] : ["#d5d5d8", "#d5d5d8", "#d5d5d8"]).forEach((c) => el("i", { style: { background: c } }, row));
  }
  // A note, with the line that gets copied.
  // inset: how far the text stands from the left edge, where the usual 42 leave too little room on the right.
  function note(parent, N, clip, { x, y, w, h, inset }) {
    const root = el("div.mwin", { style: box(x, y, w, h) }, parent), tools = el("div.tools", {}, root);
    lights(tools);
    el("i.gap", {}, tools);
    ["textformat", "checklist", "photo", "square.and.arrow.up", "square.and.pencil"].forEach((s) => sym(s, 15, "currentColor", tools));
    const body = el("div.note-body", { style: inset ? { left: inset + "px" } : {} }, root);
    el("div.date", { text: N.date }, body);
    el("div.title", { text: N.title }, body);
    const line = el("div.line.head", {}, body), sel = el("i.sel", {}, line), text = el("span", { text: clip }, line);
    N.lines.forEach((t) => el("div.line", { text: t }, body));
    return { root, line, sel, text };
  }

  // A card of the history. a: [device, app, time, days, kind, content, more]
  function card(parent, C, a, { w = 242, h = 258, n = 0, keys = "⌘" } = {}) {
    const [dev, app, time, , kind, content, more = {}] = a, root = el("div.card", { style: { width: w + "px", height: h + "px" } }, parent);
    if (kind === "photo") el("div.pic", {}, root, more.photo ? "<img src='/assets/lisbon.jpg' alt=''>" : receipt(C.receipt));
    if (kind === "color") {
      const light = parseInt(content.slice(1, 3), 16) * 299 + parseInt(content.slice(3, 5), 16) * 587 + parseInt(content.slice(5, 7), 16) * 114 >= 150000;
      const s = el("div.swatch", { style: { background: content, color: light ? "#000" : "#fff" } }, root);
      el("b", { text: content }, s); el("small", { text: more.rgb }, s);
    }
    if (kind === "link") {
      const ph = Math.round(w / 1.9);
      el("div.art", { style: { height: ph + "px" } }, root, ART[more.art]);
      el("div.ltitle", { text: content, style: { top: 50 + ph + 9 + "px" } }, root);
      el("div.lhost", { text: more.host }, root);
    }
    if (kind === "code") el("div.code", { text: content }, root);
    if (kind === "text") el("div.what" + (content.length <= 16 ? ".short" : content.length > 60 ? ".long" : ""), { text: content }, root);
    const src = el("div.src", {}, root);
    sym(DEV[dev], 15, "currentColor", el("div.t", {}, src));
    const who = el("div", {}, src);
    el("b", { text: dev === "mac" ? C.self.mac : C.dev[dev] }, who);
    el("small", { text: (app ? app + " · " : "") + time }, who);
    const marks = el("div.marks", {}, root), onPic = kind === "photo" || kind === "color";
    let hit = null;
    if (more.size) el("span.pill.pic", { text: more.size }, marks);
    if (more.keywords) {
      const p = el("span.pill.iris", {}, marks);
      more.keywords.forEach((k, i) => { const s = el("span", { text: "#" + k }, p); if (i === 0) hit = s; });
    }
    el("i.gap", {}, marks);
    const num = el("span.pill" + (onPic ? ".pic" : ""), { text: keys + n }, marks);
    if (n === "") num.style.display = "none";
    return { root, num, hit, w, h };
  }
  function said(parent, C) {
    const s = el("div.said", {}, parent);
    sym("checkmark.circle.fill", 40, "currentColor", s);
    el("span", { text: C.ui.copied }, s);
    return s;
  }

  // The row of cards along the bottom.
  function bar(parent, C, folders) {
    const root = el("div.hbar", {}, parent);
    el("i.grip", {}, root);
    const upper = el("div.upper", {}, root), field = el("div.field", {}, upper);
    sym("magnifyingglass", 13, "#77777c", field);
    const q = el("span.q", {}, field), caret = el("i.caret", {}, field), hint = el("span.hint", { text: C.ui.search }, field);
    el("i.gap", {}, field);
    sym("line.3.horizontal.decrease.circle", 15, "#77777c", field);
    const kinds = el("div.kinds", {}, upper);
    C.ui.filters.forEach((f, i) => el("span" + (i ? "" : ".on"), { text: f }, kinds));
    el("i.rule", {}, kinds);
    const shown = folders.map(([name, count]) => { const p = el("div.fpill", {}, kinds); sym("folder.fill", 12, "currentColor", p); el("span", { text: name, style: { padding: "0" } }, p); el("em", { text: count }, p); return p; });
    el("i.gap", {}, upper);
    const state = el("div.state", {}, upper);
    el("i.dot", {}, state);
    el("span", { text: C.ui.connected(4) }, state);
    const btns = el("div.btns", {}, upper);
    ["rectangle.compress.vertical", "gearshape", "ellipsis.circle"].forEach((s) => sym(s, 16, "currentColor", btns));
    const rows = el("div.rows", {}, root);
    return { root, q, caret, hint, rows, field, kinds, shown };
  }

  function smallCard(parent, C, { w, h = 58, title, dev, when, kind = "text.alignleft" }) {
    const root = el("div.scard", { style: { left: "0", top: "0", width: w + "px", height: h + "px" } }, parent);
    sym(kind, 16, "currentColor", el("div.t", {}, root));
    const c = el("div", {}, root), b = el("b", { text: title }, c), s = el("small", {}, c);
    sym(DEV[dev], 11, "currentColor", s);
    el("span", { text: C.dev[dev] + " · " + when }, s);
    return { root, title: b };
  }

  // "Add device" with its code. The plate stands where film.js can put the camera.
  function addDevice(parent, C, { x, y, w, h, q, col }) {
    const win = el("div.adddev", { style: box(x, y, w, h) }, parent), tools = el("div", { style: { position: "absolute", left: "16px", top: "16px" } }, win);
    lights(tools);
    const root = el("div.col", { style: { width: col + "px" } }, win), side = el("div.side", { style: { left: col + "px" } }, win);
    el("h3", { text: C.ui.nearby, style: { top: "38px" } }, side);
    C.ui.nearbyInfo.forEach((t, i) => el("div", { text: t, style: { top: 62 + i * 17 + "px", fontSize: "12.5px", color: "#7c7c80" } }, side));
    // Off, as it is at first. It is about computers; a phone asks by itself.
    const sw = el("div", { style: { top: "116px", width: "30px", height: "18px", borderRadius: "9px", background: "#d3d3d8" } }, side);
    el("i", { style: { position: "absolute", left: "2px", top: "2px", width: "14px", height: "14px", borderRadius: "50%", background: "#fff" } }, sw);
    el("div", { text: C.ui.history, style: { top: "116px", left: "60px", fontSize: "13px", lineHeight: "18px" } }, side);
    el("div", { text: C.ui.looking, style: { top: "260px", left: "0", right: "0", textAlign: "center", fontSize: "13px", fontWeight: "500", color: "#7c7c80" } }, side);
    el("h3", { text: C.ui.scanTitle, style: { top: "38px" } }, root);
    const plate = el("div.plate", { style: Object.assign(box((col - q) / 2, 72, q, q), { borderRadius: q * 0.08 + "px" }) }, root, NC_ICONS.brand.qrSite);
    const mark = el("div", { style: Object.assign(box(q * 0.4, q * 0.4, q * 0.2, q * 0.2), { position: "absolute", borderRadius: q * 0.045 + "px", overflow: "hidden" }) }, plate, NC_ICONS.brand.tile);
    const p = el("p", { style: { top: 72 + q + 14 + "px" } }, root);
    C.ui.scanInfo.forEach((t, i) => { if (i) el("br", {}, p); p.appendChild(document.createTextNode(t)); });
    el("small", { text: C.ui.newCode, style: { top: 72 + q + 56 + "px" } }, root);
    return { root: win, plate, mark };
  }

  // ---------------------------------------------------------------- Windows
  function taskbar(parent, clock) {
    const root = el("div.taskbar", {}, parent), start = el("div.b.start", {}, root);
    for (let i = 0; i < 4; i++) el("i", {}, start);
    icon("f", "search", 19, el("div.b", {}, root));
    icon("f", "folder_filled", 21, el("div.b", { style: { color: "#e5a521" } }, root));
    icon("f", "globe", 20, el("div.b", { style: { color: "#2a78d8" } }, root));
    icon("f", "chat_filled", 20, el("div.b", { style: { color: "#44454c" } }, root));
    const tray = el("div.tray", {}, root);
    icon("brand", "mono", 17, tray); icon("f", "wifi_1", 17, tray); icon("f", "speaker_2", 17, tray);
    const c = el("div.clock", {}, tray);
    clock.forEach((t) => el("div", { text: t }, c));
    return root;
  }
  function controls(parent) { const c = el("div.ctl", {}, parent); ["subtract", "square", "dismiss"].forEach((n) => icon("f", n, 13, el("i", {}, c))); return c; }

  function chat(parent, T, { x, y, w, h, input = 56 }) {
    const root = el("div.wwin", { style: box(x, y, w, h) }, parent), tb = el("div.tb", {}, root);
    icon("f", "chat_filled", 15, tb);
    el("span", { text: T.title }, tb);
    controls(tb);
    const list = el("div.chat-list", { style: { bottom: input + "px" } }, root);
    el("div.chat-av", { text: T.init, style: { left: "12px", bottom: "68px" } }, list);
    el("div.chat-who", { text: T.who, style: { left: "54px", bottom: "104px" } }, list);
    const ask = el("div.bub.in", { text: T.ask, style: { left: "54px", bottom: "62px" } }, list);
    const mine = el("div.bub.out", { style: { right: "12px", bottom: "14px" } }, list);
    const inp = el("div.chat-in", { style: { height: input + "px" } }, root), field = el("div.box", {}, inp);
    const text = el("span", {}, field), caret = el("i.caret", {}, field), hint = el("span.hint", { text: T.hint }, field);
    return { root, list, ask, mine, field, text, caret, hint };
  }

  function browser(parent, T, { x, y, w, h }) {
    const root = el("div.wwin.edge", { style: box(x, y, w, h) }, parent), tabs = el("div.tabs", {}, root), tab = el("div.tab", {}, tabs);
    icon("f", "globe", 14, tab); el("span", { text: T.tab }, tab); el("i.gap", {}, tab); icon("f", "dismiss", 11, tab);
    controls(tabs);
    const nav = el("div.nav", {}, root);
    ["arrow_left", "arrow_right", "arrow_clockwise"].forEach((n) => icon("f", n, 16, nav));
    const addr = el("div.addr", {}, nav);
    icon("f", "lock_closed_filled_16", 12, addr); el("span", { text: T.url }, addr);
    icon("f", "more_horizontal", 16, nav);
    const page = el("div.page", {}, root);
    return { root, page };
  }
  function verifyPage(page, T, { x, y }) {
    const root = el("div", {}, page);
    el("h2", { text: T.verify, style: { left: x + "px", top: y + "px" } }, root);
    el("p", { text: T.verifyInfo, style: { left: x + "px", top: y + 34 + "px" } }, root);
    const boxes = el("div.code6", { style: { left: x + "px", top: y + 63 + "px" } }, root), digits = [];
    for (let i = 0; i < 6; i++) digits.push(el("i", {}, boxes));
    const caret = el("i.caret", { style: { position: "absolute", left: "21px", top: "17px", width: "2px", height: "22px", borderRadius: "0", boxShadow: "none" } }, boxes);
    const ok = el("div.okline", { style: { left: x + "px", top: y + 128 + "px" } }, root);
    icon("f", "checkmark_circle_filled", 22, ok);
    el("span", { text: T.ok }, ok);
    return { root, boxes, digits, caret, ok };
  }
  function formPage(page, T, { x, y, w, step, cols = 1 }) {
    const root = el("div.form", {}, page), fields = [];
    el("h2", { text: T.form, style: { left: x + "px", top: y + "px" } }, root);
    T.fields.forEach((name, i) => {
      const f = el("div.f", { style: { left: x + (i % cols) * (w + 12) + "px", top: y + 44 + Math.floor(i / cols) * step + "px", width: w + "px" } }, root);
      el("label", { text: name }, f);
      const b = el("div.field", { style: { width: w + "px" } }, f);
      fields.push({ box: b, text: el("span", {}, b), caret: el("i.caret", {}, b) });
    });
    return { root, fields };
  }

  // The notice for a code (ToastWindow), and what it says when the code is in. The clip draws the edge around them.
  function doneToast(parent, C) {
    const root = el("div.toast.asks", { style: { left: "0", top: "0", width: "236px", height: "60px", boxShadow: "none" } }, parent);
    icon("f", "phone", 17, el("div.c", { style: { top: "14px" } }, root));
    el("div.t", { text: C.ui.entered, style: { top: "21px", whiteSpace: "nowrap" } }, root);
    return { root };
  }
  // With the measures of the screenshots of 1.9: the button that types the code into the app in front has a row of its own, the two others stand below it.
  const CODE = { w: 330, h: 175 };
  function codeToast(parent, C) {
    const root = el("div.toast.asks", { style: { left: "0", top: "0", width: CODE.w + "px", height: CODE.h + "px", boxShadow: "none" } }, parent);
    icon("f", "phone", 17, el("div.c", { style: { left: "13px", top: "10px" } }, root));
    const ask = el("div", {}, root), button = (kind, text, x, y, w) => el(kind, { text, style: Object.assign(box(x, y, w, 31.4), { fontSize: "14px" }) }, ask);
    el("div.t", { text: C.ui.code(C.dev.phone), style: { left: "56px", top: "11.3px", width: "236px", lineHeight: "17.5px", wordBreak: "keep-all" } }, ask);
    el("div.n", { text: C.grouped, style: { left: "56px", top: "49px", fontSize: "26px", letterSpacing: "3.4px", webkitTextStroke: "0.5px" } }, ask);
    const go = button("div.wbtn.main", C.ui.enterIn(C.browser), 56, 91.3, 235);
    button("div.wbtn", C.ui.copy, 56, 131, 113.5); button("div.wbtn", C.ui.notNow, 177.5, 131, 113.5);
    return { root, ask, go };
  }
  function arrival(parent, C, { w = 350, from, text }) {
    const root = el("div.toast", { style: { left: "0", top: "0", width: w + "px", height: "58px" } }, parent);
    icon("f", DEVW[from], 17, el("div.c", { style: { top: "13px" } }, root));
    el("div.t", { text: C.ui.copiedFrom(C.dev[from]), style: { top: "10px", whiteSpace: "nowrap" } }, root);
    el("div.p", { text, style: { top: "30px", fontSize: "13px" } }, root);
    return { root, w, h: 58 };
  }
  // The beginning of the menu of an item (ClipMenu.cs).
  function menu(parent, C, { x, y, w }) {
    const root = el("div.wmenu", { style: { left: x + "px", top: y + "px", width: w + "px" } }, parent);
    const line = (from, name, text, keys) => { const r = el("div", {}, root); icon(from, name, 17, r); el("span", { text }, r); if (keys) el("em", { text: keys }, r); return r; };
    line("f", "copy", C.ui.copy, "Enter"); line("f", "clipboard_paste", C.ui.pasteNow, "Alt+Enter"); line("f", "zoom_in", C.ui.viewLarge, "Space");
    const split = line("f", "text_number_list_ltr", C.ui.split(4));
    return { root, split };
  }
  function queue(parent, C, items, w = 312) {
    const root = el("div.queue", { style: { left: "0", top: "0", width: w + "px", height: 44 + items.length * 38 + 46 + "px" } }, parent), head = el("div.h", {}, root);
    el("span", { text: C.ui.queue }, head);
    const count = el("em", {}, head);
    icon("f", "dismiss", 13, head);
    const rows = items.map((t, i) => {
      const r = el("div.r", { style: { top: 42 + i * 38 + "px" } }, root), m = el("span.m", {}, r);
      const n = el("span", { text: i + 1 }, m), play = icon("f", "play_filled", 13, m), ok = icon("f", "checkmark_filled", 15, m);
      const text = el("span", { text: t }, r), next = el("small", { text: C.ui.next }, r);
      return { root: r, n, play, ok, text, next };
    });
    const foot = el("div.f", { style: { bottom: "8px" } }, root);
    [C.ui.back, C.ui.skip, C.ui.end].forEach((t) => el("span", { text: t }, foot));
    const done = el("div.done", { style: { bottom: "12px" } }, root);
    icon("f", "checkmark_circle_filled", 19, el("span", { style: { color: "#16a34a", display: "inline-flex" } }, done));
    el("span", { text: C.ui.allPasted }, done);
    return { root, count, rows, foot, done, w, h: 44 + items.length * 38 + 46 };
  }
  function slide(parent, T) {
    const root = el("div.slide", {}, parent);
    el("small", { text: T.sub, style: { left: "64px", top: "46px", fontSize: "17px", color: "#6a6b72" } }, root);
    el("h1", { text: T.title, style: { left: "62px", top: "66px", fontSize: "50px", lineHeight: "66px" } }, root);
    const base = 508, left = 66, bw = 150, gap = 62;
    el("i", { style: { left: "64px", top: base + "px", width: "700px", height: "2px", background: "#1b1b1b" } }, root);
    T.bars.forEach(([name, v], i) => {
      const x = left + 40 + i * (bw + gap), h = v * 4.1;
      el("i", { style: { left: x + "px", top: base - h + "px", width: bw + "px", height: h + "px", background: i === 2 ? "#1b1b1b" : "#b9bcc6" } }, root);
      el("span", { text: v, style: { left: x + "px", width: bw + "px", top: base - h - 34 + "px", textAlign: "center", fontSize: "22px", fontWeight: "600" } }, root);
      el("span", { text: name, style: { left: x + "px", width: bw + "px", top: base + 12 + "px", textAlign: "center", fontSize: "18px", color: "#55565c" } }, root);
    });
    el("i", { style: { left: "64px", top: base - 84 * 4.1 + "px", width: "700px", height: "0", borderTop: "2px dashed #1b1b1b" } }, root);
    el("span", { text: T.goal, style: { left: "776px", top: base - 84 * 4.1 - 13 + "px", fontSize: "18px" } }, root);
    el("span", { text: T.note, style: { left: "830px", top: "88px", fontSize: "26px", fontWeight: "600" } }, root);
    return { root };
  }
  // The row of a table as an item: where it is from, and its cells.
  function sheet(parent, C, h = 52, head = 30) {
    const widths = C.cells, w = widths.reduce((a, b) => a + b, 0), root = el("div.sheet", { style: { left: "0", top: "0", width: w + "px", height: h + head + "px" } }, parent);
    const from = el("div.from", {}, root);
    icon("f", "laptop_16", 13, from);
    el("span", { text: C.dev.mac + " · " + C.sheet + " · " + C.now }, from);
    let x = 0;
    const out = C.row.map((t, i) => { const c = el("div.cell", { text: t, style: { left: x + "px", top: head + "px", width: widths[i] + "px", height: h + "px", boxShadow: (i ? "inset 1.5px 0 0 #cdd0dc, " : "") + "inset 0 1.5px 0 #cdd0dc" } }, root); x += widths[i]; return c; });
    return { root, cells: out, w, h, head, widths };
  }

  // ---------------------------------------------------------------- Android
  function droidStatus(parent, time, light) {
    const s = el("div.dstat", { style: { color: light ? "#fff" : "#1a1b21" } }, parent);
    el("span", { text: time }, s);
    icon("m", "wifi", 17, s); icon("m", "signal_cellular_alt", 16, s); icon("m", "battery_full", 17, s);
    return s;
  }
  function headsUp(parent, T, code) {
    const root = el("div.heads", { style: { top: "46px", height: "98px" } }, parent);
    icon("f", "chat_filled", 21, el("div.a", {}, root));
    const b = el("b", { text: T.from }, root);
    el("small", { text: "· " + T.now }, b);
    const p = el("p", {}, root);
    p.appendChild(document.createTextNode(T.before));
    const em = el("em", {}, p), sel = el("i", {}, em), digits = el("span", { text: code }, em);
    p.appendChild(document.createTextNode(T.after));
    return { root, sel, digits };
  }
  function droidRow(parent, C, a, y, fresh) {
    const [dev, app, time, , kind, content] = a, r = el("div.drow", { style: { top: y + "px" } }, parent), t = el("div.t", {}, r);
    if (kind === "photo") t.innerHTML = receipt(C.receipt); else if (kind === "color") t.style.background = content; else icon("m", kind === "link" ? "link" : "notes", 22, t);
    el("b", { text: kind === "photo" ? C.ui.image : content.replace(/\n/g, " ") }, r);
    el("small", { text: (dev === "phone" && !fresh ? C.self.phone : C.dev[dev]) + (app ? " · " + app : "") + " · " + time }, r);
    return r;
  }
  // fresh: the phone that has just been added. It has nothing yet, and then the history of the others comes in.
  function droidHome(parent, C, rows, fresh) {
    const root = el("div.dapp", {}, parent), top = el("div.top", {}, root);
    el("div.bm", {}, top, NC_ICONS.brand.tile);
    el("span", { text: "Nearclip" }, top);
    const chip = el("div.chip", {}, top);
    el("i.dot", {}, chip); el("span", { text: C.ui.connectedShort(fresh ? 5 : 4) }, chip);
    const alone = el("div.chip", {}, top);
    icon("m", "add", 18, alone); el("span", { text: C.ui.addDevice }, alone);
    icon("m", "settings", 24, top);
    const s = el("div.srch", {}, root);
    icon("m", "search", 23, s); el("span", { text: C.ui.search }, s);
    const kinds = el("div.dkinds", {}, root);
    C.ui.filters.forEach((f, i) => { const k = el("span" + (i ? "" : ".on"), {}, kinds); if (!i) icon("m", "check", 17, k); el("i", { text: f }, k); });
    const none = el("div.dnone", {}, root);
    icon("m", "devices", 27, none); el("b", { text: C.ui.noDevices }, none);
    C.ui.noDevicesInfo.forEach((t) => el("p", { text: t }, none));
    const get = el("div.getting", {}, root), label = el("span", {}, get), rail = el("i", {}, el("div.rail", {}, get));
    if (!fresh) for (const n of [alone, none, get]) n.style.display = "none";
    const list = el("div", { style: { position: "absolute", left: "0", right: "0", top: fresh ? "286px" : "218px", bottom: "0", overflow: "hidden" } }, root);
    const made = rows.map((a, i) => droidRow(list, C, a, i * 84, fresh));
    return { root, label, rail, get, chip, alone, none, rows: made, list };
  }
  // What the app asks after the code: with whom, and whether the history comes along (PairingDialogs.kt).
  function pairAsk(parent, C, box1) {
    const root = el("div.ask", { style: box1 }, parent);
    icon("m", "laptop_mac", 25, el("div.av", {}, root));
    const h = el("b", {}, root), p = el("p", {}, root), lines = (n, list) => list.forEach((t, i) => { if (i) el("br", {}, n); n.appendChild(document.createTextNode(t)); });
    lines(h, C.ui.pairAsk(C.dev.mac)); lines(p, C.ui.pairInfo(C.dev.mac));
    const row = el("div.hist", {}, root);
    el("span", { text: C.ui.history }, row); lines(el("small", {}, row), C.ui.historyInfo);
    const sw = el("div.dsw", {}, row), knob = el("i", {}, sw), foot = el("div.acts", {}, root);
    el("span", { text: C.ui.cancel }, foot);
    return { root, sw, knob, yes: el("span", { text: C.ui.pair }, foot) };
  }
  function paired(parent, C, box1) {
    const root = el("div.ask.done", { style: box1 }, parent);
    icon("m", "check", 34, el("div.ok", {}, root));
    el("b", { text: C.ui.paired }, root);
    const p = el("p", {}, root);
    C.ui.pairedWith(C.dev.mac).forEach((t, i) => { if (i) el("br", {}, p); p.appendChild(document.createTextNode(t)); });
    const foot = el("div.acts", {}, root);
    el("span", { text: C.ui.done }, foot); el("span", { text: C.ui.test }, foot);
    return { root };
  }

  // The page behind the code, as the phone shows it (website/public/pair/index.html). It leads into the app, or to the store first.
  function pairPage(parent, C) {
    const P = C.ui.page, root = el("div.web", {}, parent), top = el("div.addr", {}, root);
    icon("m", "lock", 15, top); el("span", { text: "ivlis-studio.github.io" }, top);
    const main = el("div.inner", {}, root), brand = el("div.brand", {}, main);
    el("i", {}, brand, NC_ICONS.brand.tile); el("span", { text: "Nearclip" }, brand);
    el("h1", { text: P.title(C.dev.mac) }, main); el("p", { text: P.lead }, main);
    const open = el("div.button", { text: P.open }, main);
    el("p.info", { text: P.openInfo }, main);
    const get = el("div.get", {}, main);
    el("h2", { text: P.get }, get); el("p", { text: P.getInfo }, get); el("div.button", { text: P.store }, get);
    return { root, open };
  }

  // ---------------------------------------------------------------- iOS and iPadOS
  function iosStatus(parent, time) {
    const s = el("div.istat", {}, parent);
    el("span", { text: time }, s); el("i.gap", {}, s);
    sym("cellularbars", 18, "currentColor", s); sym("wifi", 17, "currentColor", s); sym("battery.100percent", 26, "currentColor", s);
    return s;
  }
  // self: the device on whose screen it stands. It calls itself "This iPhone".
  function iosRow(parent, C, a, { y, h = 73, last, self = "iphone" }) {
    const [dev, app, time, , kind, content, more = {}] = a, r = el("div.irow", { style: { top: y + "px", height: h + "px" } }, parent);
    const t = el("div.t" + (kind === "link" ? ".link" : ""), { style: { top: (h - 44) / 2 + "px" } }, r);
    if (kind === "photo") t.innerHTML = receipt(C.receipt); else if (kind === "color") t.style.background = content; else sym(kind === "link" ? "link" : "text.alignleft", 18, "currentColor", t);
    el("b", { text: kind === "photo" ? C.ui.image + " · " + more.size.split(" · ")[1] : content.replace(/\n/g, " "), style: { top: h / 2 - 22 + "px" } }, r);
    const s = el("small", { style: { top: h / 2 + 4 + "px" } }, r);
    sym(DEV[dev], 12, "currentColor", s);
    el("span", { text: (dev === self ? C.self[dev] : C.dev[dev]) + (app ? " · " + app : "") + " · " + time }, s);
    if (!last) el("i.sep", {}, r);
    return r;
  }
  function iosHome(parent, C, rows) {
    const root = el("div.home", {}, parent);
    sym("arrow.left.arrow.right.circle", 24, "var(--iris)", el("div.glassy", { style: Object.assign(box(16, 62, 44, 44), { borderRadius: "22px" }) }, root));
    const tr = el("div.glassy", { style: Object.assign(box(284, 62, 102, 44), { borderRadius: "22px", gap: "26px" }) }, root);
    sym("plus", 20, "var(--iris)", tr); sym("gearshape", 22, "var(--iris)", tr);
    el("h1", { text: "Nearclip", style: { left: "17px", top: "120px" } }, root);
    const st = el("div.istatus", { style: box(16, 170, 370, 70) }, root);
    sym("dot.radiowaves.left.and.right", 21, "var(--online)", el("div.r", {}, st));
    el("b", { text: C.ui.connected(4) }, st);
    el("small", { text: [C.dev.mac, C.dev.pc, C.dev.phone].join(", "), style: { width: "180px" } }, st);
    const av = el("div.avs", {}, st);
    ["mac", "pc", "smartphone"].forEach((d) => sym(DEV[d] || d, 14, "currentColor", el("i", {}, av)));
    const chips = el("div.chips", { style: { left: "76px", top: "256px" } }, root), syms = ["square.stack", "text.alignleft", "link", "photo", "pin"];
    sym("line.3.horizontal.decrease.circle", 24, "var(--iris)", el("div", { style: { position: "absolute", left: "40px", top: "261px" } }, root));
    C.ui.filters.forEach((f, i) => { const c = el("span" + (i ? "" : ".on"), {}, chips); sym(syms[i], 16, "currentColor", c); el("i", { text: f }, c); });
    el("h2", { text: C.ui.today, style: { left: "33px", top: "308px" } }, root);
    const group = el("div.group", { style: { left: "16px", top: "338px", width: "370px", height: "560px" } }, root), list = el("div", { style: { position: "absolute", left: "0", right: "0", top: "0" } }, group);
    rows.forEach((a, i) => iosRow(list, C, a, { y: i * 73 }));
    const first = iosRow(group, C, C.history[0], { y: 0 });
    const secret = iosRow(group, C, ["iphone", "", C.now, 0, "text", C.gossip], { y: 0 });
    el("div", { style: { position: "absolute", left: "0", right: "0", bottom: "0", height: "160px", background: "#f2f2f7" } }, root);
    const send = el("div.sendbar", { style: box(12, 716, 378, 60) }, root), c = el("div.c", {}, send);
    const icons = { idle: sym("paperplane.fill", 18, "currentColor", c), image: sym("photo", 19, "currentColor", c), text: sym("text.alignleft", 18, "currentColor", c) };
    const title = el("b", {}, send), sub = el("small", {}, send), go = el("div.go", {}, send);
    sym("doc.on.clipboard", 17, "currentColor", go); el("span", { text: C.ui.paste }, go);
    const se = el("div.isearch", { style: box(28, 790, 346, 50) }, root);
    sym("magnifyingglass", 18, "#3c3c40", se); el("span", { text: C.ui.search }, se);
    const toast = el("div.itoast", {}, root);
    const plane = sym("paperplane.fill", 17, "var(--iris)", toast), check = sym("checkmark.circle.fill", 18, "var(--online)", toast);
    const said = el("span", {}, toast), undo = el("div.undo", { text: C.ui.takeBack }, toast);
    return { root, list, first, secret, send, icons, title, sub, go, toast, plane, check, said, undo };
  }
  function ipadHome(parent, C, { w, h }) {
    const root = el("div.home", {}, parent), st = el("div.istat", { style: { height: "30px", padding: "0 26px", fontSize: "14px" } }, root);
    el("span", { text: C.note.clock.replace(/ (오후|)?\s?\d+:\d+.*/, "") }, st); el("i.gap", {}, st); sym("wifi", 15, "currentColor", st); sym("battery.100percent", 24, "currentColor", st);
    el("h1", { text: "Nearclip", style: { left: "28px", top: "84px" } }, root);
    const tr = el("div.glassy", { style: Object.assign(box(w - 420, 40, 102, 44), { borderRadius: "22px", gap: "26px" }) }, root);
    sym("plus", 20, "var(--iris)", tr); sym("gearshape", 22, "var(--iris)", tr);
    const se = el("div.isearch", { style: box(w - 304, 40, 280, 44) }, root);
    sym("magnifyingglass", 17, "#3c3c40", se); el("span", { text: C.ui.search }, se);
    const chips = el("div.chips", { style: { left: "28px", top: "138px" } }, root), syms = ["square.stack", "text.alignleft", "link", "photo", "pin"];
    C.ui.filters.forEach((f, i) => { const c = el("span" + (i ? "" : ".on"), {}, chips); sym(syms[i], 16, "currentColor", c); el("i", { text: f }, c); });
    el("h2", { text: C.ui.pinned, style: { left: "44px", top: "192px" } }, root);
    const group = el("div.group", { style: { left: "24px", top: "222px", width: w - 48 + "px", height: C.folders.length * 74 + "px" } }, root);
    const folders = C.folders.map(([name, count], i) => {
      const r = el("div.irow", { style: { top: i * 74 + "px", height: "74px" } }, group), flash = el("i", { style: { position: "absolute", inset: "0", background: "rgba(76,91,245,0.16)", opacity: "0" } }, r);
      sym("folder.fill", 30, "var(--iris)", el("div", { style: { position: "absolute", left: "23px", top: "22px" } }, r));
      const b = el("div.fold", { text: name, style: { top: "26px" } }, r), n = el("div.count", { text: count, style: { top: "27px" } }, r);
      sym("chevron.right", 14, "#b9b9be", el("div", { style: { position: "absolute", right: "20px", top: "29px" } }, r));
      sym("ellipsis", 19, "#8a8a8e", el("div", { style: { position: "absolute", right: "56px", top: "27px" } }, r));
      if (i < C.folders.length - 1) el("i.sep", {}, r);
      return { root: r, flash, name: b, count: n };
    });
    const ty = 222 + C.folders.length * 74;
    el("h2", { text: C.ui.today, style: { left: "44px", top: ty + 18 + "px" } }, root);
    const rest = el("div.group", { style: { left: "24px", top: ty + 48 + "px", width: w - 48 + "px", height: "400px" } }, root);
    C.history.slice(1, 6).forEach((a, i) => iosRow(rest, C, a, { y: i * 73, self: "ipad" }));
    return { root, folders, group };
  }

  // ---------------------------------------------------------------- hands
  function key(parent, kind, label, { w = 184, sub } = {}) {
    const root = el("div.key." + kind, { style: { width: w + "px", height: "190px" } }, parent);
    el("div.side", {}, root);
    const face = el("div.face" + (sub ? ".two" : "") + (label.length > 1 && !sub ? ".wide" : ""), {}, root);
    el("span", { text: label }, face);
    if (sub) el("small", { text: sub }, face);
    return { root, face, w };
  }
  const ARROW = "M0 0V17.2L4 13.6L6.7 19.9L9.6 18.7L6.9 12.5H12.4Z", BEAM = "M-4 -10Q0 -10 0 -7Q0 -10 4 -10M0 -7V7M-4 10Q0 10 0 7Q0 10 4 10";
  function pointer(parent, white) {
    const root = el("div.pointer", {}, parent), svg = el("svg", { width: 1, height: 1 }, root);
    const arrow = el("path", { d: ARROW, fill: white ? "#fff" : "#000", stroke: white ? "#000" : "#fff", "stroke-width": white ? 1.1 : 1.5, "stroke-linejoin": "round" }, svg);
    const beam = el("g", { fill: "none", "stroke-linecap": "round" }, svg);
    el("path", { d: BEAM, stroke: "#fff", "stroke-width": 3.6 }, beam);
    el("path", { d: BEAM, stroke: "#000", "stroke-width": 1.5 }, beam);
    return { root, svg, arrow, beam };
  }
  function finger(parent) { const root = el("div.finger", {}, parent), ring = el("i", {}, root), dot = el("b", {}, root); return { root, ring, dot }; }

  window.UI = { DEV, box, receipt, ART, menubar, note, card, said, bar, smallCard, addDevice, taskbar, chat, browser, verifyPage, formPage, doneToast, codeToast, CODE, arrival, menu, queue, slide, sheet, droidStatus, headsUp, droidHome, pairAsk, paired, pairPage,
    iosStatus, iosHome, iosRow, ipadHome, key, pointer, finger };
})();

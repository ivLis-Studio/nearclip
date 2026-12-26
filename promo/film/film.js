// The film: one take over one floor. A line of a note is selected, the selection runs out of the window and becomes the track on which the clip
// travels. On its way it is closed and shows the three bars of the app icon, because nobody can read it there. It opens on the devices.
// renderAt(t) draws the moment t (seconds). One beat is 0.6 s (100 BPM), the music comes in on beat 3 when the clip leaves the Mac.
(function () {
  const { clamp, lerp, prog, E, spring, keys, camera, path, el, set, show, say, mark, attr, px, move, sym, icon, rnd } = F;
  const V = window.ASPECT === "v", C = COPY[window.LANG] || COPY.en, L = LAYOUT[V ? "v" : "h"], W = L.W, H = L.H;
  const doc = document.documentElement;
  doc.style.setProperty("--W", W + "px");
  doc.style.setProperty("--H", H + "px");
  const BEAT = 0.6, b = (n) => n * BEAT, DURATION = b(83);
  const IRIS = "#4c5bf5", INK = "#101114", PAPER = "#f2f1ec";

  // ================================================================ when what happens
  const T = {
    drag: [0.22, b(1.75)], cmd: b(2), c: b(2.5), go1: b(3), at1: b(5), ctrl: b(5.75), v: b(6.25), enter: b(7),
    sms: b(9), find: b(9.4), go2: b(10.25), at2: b(11.35), click: b(12.5), said: b(12.5) + 0.26, ok: b(13.25),
    page: b(14.35), row: b(15), menu: b(15.5), split: b(16.25), paste: [b(18), b(18.75), b(19.5), b(20.25)], tab: [b(18.5), b(19.25), b(20)], all: b(20.75),
    go4: b(22), at4: b(23.75), shot: b(24), dock: b(25), tap: b(25.5), go5: b(26), at5: b(28),
    bar: b(27.25), run: b(28.5), stop: b(30.75), type: [b(31), b(33.5), b(38.5)], clear: b(38), pick: b(40.25), go6: b(41),
    pads: [b(43), b(43.75), b(44.5), b(45.25)], go7: b(46.5), at7: b(48), tap2: b(49), at8: b(50.75), toast: b(51), back: b(53.25), undo: b(55), home: b(57),
    map: [b(58), b(59), b(60)], sub: b(61.5), qr: b(64.25), phoneIn: b(65.5), lock: b(66.5), link: b(67), web: b(67.25), open: b(68.25), ask: b(68.5), sw: b(69.25), yes: b(69.75), joined: b(70), aside: b(70.6), pour: b(71), poured: b(73), dive: b(73.2), full: b(74.75), end: b(75),
  };
  const SIXTEENTH = b(0.25);

  // ================================================================ the floor
  const stage = document.getElementById("stage");
  const world = el("div.world", {}, stage), floor = el("div.layer", {}, world), words = el("div.layer", {}, world), devices = el("div.layer", {}, world);
  const ways = el("svg.track", { width: 1, height: 1 }, world), top = el("div.layer", {}, world);
  for (const name of ["iris", "ink"]) for (const [x, y, w, h] of L.zones[name]) el("div.zone", { style: Object.assign(UI.box(x, y, w, h), { background: name === "iris" ? IRIS : INK }) }, floor);
  const zoneOf = (x, y) => ["ink", "iris"].find((name) => L.zones[name].some(([zx, zy, zw, zh]) => x > zx && x < zx + zw && y > zy && y < zy + zh)) || "paper";
  // The names of the networks belong to the map and only stand there.
  const zoneNames = el("div.layer", {}, floor);
  for (const [name, [x, y, size, tall]] of Object.entries(L.zoneNames)) el("div.zone-name", { text: tall ? C.zones[name].replace(/ (?=\S+$)/, "\n") : C.zones[name], style: { left: x + "px", top: y + "px", fontSize: size + "px", whiteSpace: "pre", lineHeight: "1.1", color: name === "home" ? INK : "#fff" } }, zoneNames);

  // ---------------------------------------------------------------- devices
  const FRAME = { mac: [13, 21, 11], pc: [11, 13, 5], ipad: [21, 44, 24], phone: [10, 52, 43], iphone: [11, 65, 55], fresh: [10, 52, 43] };
  function makeDevice(name, d, parent = devices) {
    const [bz, r, sr] = FRAME[name], root = el("div.device", { style: { transform: move(d.x, d.y, d.s) } }, parent), z = zoneOf(d.x + (d.w * d.s) / 2, d.y + 40);
    const body = el("div.body", { style: Object.assign(UI.box(-bz, -bz, d.w + 2 * bz, d.h + 2 * bz), { borderRadius: r + "px", background: z === "ink" ? "#3b3c42" : "#17181b" }) }, root);
    if (name === "mac") { body.style.borderRadius = "21px 21px 6px 6px"; el("div.foot", { style: Object.assign(UI.box(-62, d.h + bz, d.w + 124, 15), { borderRadius: "2px 2px 12px 12px", background: "#c4c3bd" }) }, root); }
    const screen = el("div.screen", { style: { width: d.w + "px", height: d.h + "px", borderRadius: sr + "px", background: z === "ink" ? INK : z === "iris" ? IRIS : PAPER } }, root);
    return { name, root, screen, body, d, at: (x, y) => [d.x + x * d.s, d.y + y * d.s], frame: [d.x - bz * d.s, d.y - bz * d.s, (d.w + 2 * bz) * d.s, (d.h + 2 * bz) * d.s + (name === "mac" ? 15 * d.s : 0)], box: [d.x - bz * d.s - 180, d.y - bz * d.s, (d.w + 2 * bz) * d.s + 360, (d.h + 2 * bz) * d.s + 60] };
  }
  const mac = makeDevice("mac", L.dev.mac), pc = makeDevice("pc", L.dev.pc), ipad = makeDevice("ipad", L.dev.ipad), phone = makeDevice("phone", L.dev.phone), iphone = makeDevice("iphone", L.dev.iphone);
  const all = [mac, pc, ipad, phone, iphone];

  // ---------------------------------------------------------------- words on the floor
  const signs = {};
  function sign(name, light, lines = C.signs[name], place = L.signs[name], sub) {
    let parent = words, x, y, size;
    if (Array.isArray(place)) [x, y, size] = place; else { parent = { mac, pc }[place.on].screen; [x, y, size] = place.at; }
    const root = el("div.sign" + (light ? ".light" : "") + (sub ? ".sub" : ""), { style: Object.assign({ transform: move(place.right ? 0 : x, y), fontSize: size + "px" }, place.right ? { left: "auto", right: parent.offsetWidth - x + "px" } : {}) }, parent);
    const rows = lines.map((t) => el("div", { text: t }, root));
    signs[name] = root;
    // Each line is there from one frame to the next and settles, like a stamp.
    return { root, rows, draw(t, from, step = 0.1, to = Infinity) {
      show(root, t >= (Array.isArray(from) ? from[0] : from) && t < to);
      rows.forEach((r, i) => { const at = Array.isArray(from) ? from[i] : from + i * step, u = t - at; set(r, { visibility: u >= 0 ? "visible" : "hidden", transform: u > 0.5 || u < 0 ? "none" : "translateY(" + ((1 - spring(u, 0.24, 0.62)) * 0.11 * size).toFixed(2) + "px)" }); });
    } };
  }
  const S = {
    copy: sign("copy"), paste: sign("paste", true), code: sign("code", true), photo: sign("photo", true), folders: sign("folders"), oops: sign("oops", true),
    map: sign("map", V), mapSub: sign("mapSub", V, V ? C.signs.mapSubV : C.signs.mapSub, L.signs.mapSub, true),
  };

  // ================================================================ the Mac
  const macBar = UI.menubar(mac.screen, C.note);
  const note = UI.note(mac.screen, C.note, C.clip, L.note);
  S.history = sign("history"); S.qr = sign("qr");
  // How many things the history holds, counted while the cards run past.
  S.count = sign("count", false, ["0"]); S.count.root.style.color = IRIS;
  // What is typed into the search, in the size of the words on the floor. On the narrow picture it takes a second line.
  const typed = el("div.sign", { style: { left: L.typed.x + "px", top: "auto", bottom: L.typed.bottom + "px", width: L.typed.w + "px", fontSize: L.typed.size + "px", whiteSpace: "pre-wrap" } }, mac.screen);
  const typedText = el("span", {}, typed), typedCaret = el("i", { style: { display: "inline-block", verticalAlign: "-0.12em", width: "0.045em", height: "0.94em", background: IRIS, marginLeft: "0.07em" } }, typed);
  // The keyword the first letters stand for, taken out of the card and set next to them.
  const typedHit = el("span", { text: "#" + C.history[24][6].keywords[0], style: { display: "inline-block", background: IRIS, color: "#fff", borderRadius: "0.2em", padding: "0 0.2em 0 0.16em", margin: V ? "0.12em 0 0" : "0 0 0 0.24em", lineHeight: "1.16", whiteSpace: "nowrap" } }, typed);
  if (V) Object.assign(typedHit.style, { display: "block", width: "max-content" });
  const bar = UI.bar(mac.screen, C, C.folders);
  const add = UI.addDevice(mac.screen, C, L.add);

  // ================================================================ the PC
  const chat = UI.chat(pc.screen, C.chat, L.chat);
  const edge = UI.browser(pc.screen, C.site, L.browser);
  const verify = UI.verifyPage(edge.page, C.site, L.verify), form = UI.formPage(edge.page, C.site, L.form);
  S.table = sign("table", true);
  UI.taskbar(pc.screen, C.chat.clock);
  const slide = UI.slide(pc.screen, C.slide);
  const menu = UI.menu(pc.screen, C, L.menu);

  // ================================================================ the phones and the iPad
  UI.droidStatus(phone.screen, "2:41", true);
  const heads = UI.headsUp(phone.screen, C.sms, C.code), droid = UI.droidHome(phone.screen, C, C.history.slice(0, 9)), droidTime = UI.droidStatus(phone.screen, "2:43", false);
  const home = UI.iosHome(iphone.screen, C, [C.history[3], C.history[4], C.history[6], C.history[2], C.history[7]]);
  UI.iosStatus(iphone.screen, "2:42");
  el("div.island", {}, iphone.screen);
  const pad = UI.ipadHome(ipad.screen, C, L.dev.ipad);

  // ================================================================ the ways of the clip, and the track it leaves
  const clipDefs = el("defs", {}, ways), BAND = 106;
  { const c = el("clipPath", { id: "zone-iris" }, clipDefs); L.zones.iris.forEach(([x, y, w, h]) => el("rect", { x, y, width: w, height: h }, c)); }
  // The track is Iris. Where the floor has that colour it is ink.
  function way(points, radius = 170) {
    const p = path(points, radius), g = el("g", {}, ways);
    const lines = [IRIS, INK].map((color, i) => el("path", Object.assign({ d: p.d, fill: "none", stroke: color, "stroke-width": BAND }, i ? { "clip-path": "url(#zone-iris)" } : {}), g));
    // Shows the piece from s0 to s1.
    return Object.assign(p, { g, draw(s0, s1) {
      const on = s1 - s0 > 0.5;
      show(g, on);
      if (on) for (const l of lines) { attr(l, "stroke-dasharray", (s1 - s0).toFixed(1) + " " + (p.length + 10).toFixed(1)); attr(l, "stroke-dashoffset", (-s0).toFixed(1)); }
    } });
  }

  // ================================================================ the clip
  const SEAL = { w: 300, h: 368, r: 65, bars: [[54.5, 88.6, 190.9, 34.1], [54.5, 156.8, 190.9, 34.1], [54.5, 224.9, 119.3, 34.1]] };
  function Clip(faces = {}, parent = top) {
    const root = el("div.hero", {}, parent), made = {};
    for (const [name, f] of Object.entries(faces)) {
      const holder = el("div.face", { style: { width: f.w + "px", height: f.h + "px", marginLeft: -f.w / 2 + "px", marginTop: -f.h / 2 + "px" } }, root), inner = el("div", { style: { position: "absolute", left: "0", top: "0", transformOrigin: "0 0", transform: "scale(" + f.s + ")" } }, holder);
      made[name] = Object.assign({ holder, ui: f.make(inner) }, f);
    }
    const bars = SEAL.bars.map(() => el("i.bar", {}, root));
    // o: 1 open, 0 closed. From 1 to 0.45 the bars go over the lines, from there to 0 the card folds into the one of the icon.
    return { root, faces: made, draw(st) {
      show(root, !!st);
      if (!st) return;
      const { x, y, k = 1, o = 0, face, r } = st, f = made[face], cover = f ? 1 - clamp((o - 0.45) / 0.55) : 1, fold = f ? E.io3(1 - clamp(o / 0.45)) : 1;
      const fw = st.size ? st.size[0] : f && f.w, fh = st.size ? st.size[1] : f && f.h;
      const w = f ? lerp(fw, SEAL.w, fold) : SEAL.w, h = f ? lerp(fh, SEAL.h, fold) : SEAL.h, rad = f ? lerp(r == null ? f.r : r, SEAL.r, fold) : SEAL.r;
      set(root, { width: px(w), height: px(h), borderRadius: px(rad), transform: move(x - (w / 2) * k, y - (h / 2) * k, k), boxShadow: "0 0 0 " + (3 / Math.max(0.25, k)).toFixed(2) + "px rgba(16,17,20,0.14)", background: f && f.bg && fold < 0.5 ? f.bg : "#fff" });
      for (const n in made) show(made[n].holder, n === face && fold < 0.98 && cover < 0.999);
      bars.forEach((bar, i) => {
        const a = SEAL.bars[i], l = f ? f.lines[i] : a;
        const fx = f ? w / 2 - f.w / 2 + l[0] : 0, fy = f ? h / 2 - f.h / 2 + l[1] : 0, sx = w / 2 - SEAL.w / 2 + a[0], sy = h / 2 - SEAL.h / 2 + a[1];
        const c = E.out3(clamp(cover * 1.35 - i * 0.17)), bw = lerp(l[2], a[2], fold) * c, bh = lerp(l[3], a[3], fold);
        set(bar, { display: cover > 0 ? "" : "none", transform: move(lerp(fx, sx, fold), lerp(fy, sy, fold)), width: px(bw), height: px(bh), borderRadius: px(Math.min(bh, bw) / 2) });
      });
    } };
  }
  const STRIP = L.dev.pc.s * L.strip[2];
  const row3 = (x, y, w, h, gap, last = 0.62) => [[x, y, w, h], [x, y + gap, w, h], [x, y + 2 * gap, w * last, h]];
  const TOAST = L.dev.pc.s, wide = L.wide;
  const hero = Clip({
    clip: { w: 822, h: 174, r: 40, s: 3, make: (p) => UI.smallCard(p, C, { w: 274, title: C.clip, dev: "mac", when: C.now }), lines: [[150, 42, 600, 44], [150, 98, 300, 32], [150, 98, 120, 32]] },
    done: { w: 236 * TOAST, h: 60 * TOAST, r: 8 * TOAST, s: TOAST, bg: "#f3f3f3", make: (p) => UI.doneToast(p, C), lines: [[154, 60, 420, 48], [154, 60, 420, 48], [154, 60, 300, 48]] },
    code: { w: UI.CODE.w * TOAST, h: UI.CODE.h * TOAST, r: 8 * TOAST, s: TOAST, bg: "#f3f3f3", make: (p) => UI.codeToast(p, C), lines: [[56, 14, 210, 14], [56, 54, 150, 25], [56, 94, 120, 25]].map((l) => l.map((n) => n * TOAST)) },
    table: { w: 542 * STRIP, h: 82 * STRIP, r: 8 * STRIP, s: STRIP, make: (p) => UI.sheet(p, C), lines: [[13, 48, 68, 15], [109, 48, 118, 15], [259, 48, 228, 15]].map((l) => l.map((n) => n * STRIP)) },
    photo: { w: 600, h: 800, r: 26, s: 1, bg: "#f2b705", make: (p) => el("div", { style: { width: "600px", height: "800px" } }, p, UI.receipt(C.receipt)), lines: row3(60, 250, 480, 74, 120) },
    pcard: { w: 242 * mac.d.s, h: 258 * mac.d.s, r: 17 * mac.d.s, s: mac.d.s, make: (p) => UI.card(p, C, C.history[0], { n: 1 }), lines: row3(60, 260, 540, 60, 110) },
    gossip: { w: 350 * wide, h: 58 * wide, r: 8 * wide, s: wide, bg: "#f3f3f3", make: (p) => UI.arrival(p, C, { from: "iphone", text: C.gossip }), lines: [[55 * wide, 12 * wide, 150 * wide, 14 * wide], [55 * wide, 32 * wide, 180 * wide, 14 * wide], [55 * wide, 32 * wide, 90 * wide, 14 * wide]] },
  });
  const plain = [0, 1, 2, 3].map(() => Clip());
  const queueCard = UI.queue(top, C, C.row);
  set(queueCard.root, { transformOrigin: "0 0" });
  const cells = [0, 1, 2, 3].map((i) => { const n = el("div.piece", {}, top); return { n, text: el("span", { text: C.row[i], style: { position: "absolute", left: "0", top: "50%", whiteSpace: "nowrap", fontFamily: "var(--win)" } }, n) }; });

  window.FILM = { T, L, C, S, b, BEAT, SIXTEENTH, DURATION, V, W, H, world, stage, top, words, devices, ways, all, mac, pc, ipad, phone, iphone, makeDevice, zoneOf, note, zoneNames, typed, typedText, typedCaret, typedHit, bar, add, chat, edge, verify, form, slide, menu,
    heads, droid, droidTime, home, pad, way, BAND, SEAL, Clip, hero, plain, queueCard, cells, sign, IRIS, INK, PAPER };
})();

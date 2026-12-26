// The take: where the camera is, where the clip is and what the hands do, for every moment. Built on the floor of film.js.
(function () {
  const { clamp, lerp, prog, E, spring, keys, camera, path, el, set, show, say, mark, attr, px, move, sym, icon, rnd, place } = F;
  const K = FILM, { T, L, C, S, b, SIXTEENTH, DURATION, V, W, H, mac, pc, ipad, phone, iphone, way, hero, plain, Clip, IRIS, INK, PAPER } = K;
  const M = {}; // what is measured once the fonts are there
  const between = (t, a, z) => t >= a && t < z;
  const pop = (u, r = 0.32, d = 0.68) => spring(u, r, d);
  const mid = (a, c) => [(a[0] + c[0]) / 2, (a[1] + c[1]) / 2];

  // ================================================================ the row of cards on the Mac
  const LIST = C.history, NAMES = Object.assign({}, C.dev, { mac: C.self.mac }), CW = 242, CH = 258, STEP = CW + 17, LEFT = 26, CTOP = 9;
  const cards = LIST.map((a, i) => UI.card(K.bar.rows, C, a, { n: i + 1 }));
  // Older ones, for the way through thousands: the same kinds of things with other dates.
  const older = [];
  for (let i = 0; i < 26; i++) { const rest = i - 20, a = (C.older[rest] || LIST[1 + ((i * 7) % 23)]).slice(); if (rest < 0 || rest >= C.older.length) a[2] = window.LANG === "en" ? ["last mo.", "2 mo. ago", "4 mo. ago", "7 mo. ago"][i % 4] : ["지난달", "2개월 전", "4개월 전", "7개월 전"][i % 4]; older.push(UI.card(K.bar.rows, C, a, { n: "" })); }
  older.forEach((c) => show(c.num, false));
  cards.forEach((c, i) => { if (i > 8) show(c.num, false); });
  const ring = el("div.ringed", { style: { width: CW + 12 + "px", height: CH + 12 + "px" } }, K.bar.rows);
  const picked = UI.said(cards[24].root, C);

  // Every state of the search field, with the cards it finds.
  const STATES = [{ t: -1, q: "", ids: LIST.map((_, i) => i) }];
  C.typed.forEach((word, k) => {
    word.steps.forEach((q, i) => {
      const found = findCards(q, LIST, NAMES), last = STATES[STATES.length - 1];
      STATES.push({ t: T.type[k] + i * SIXTEENTH, q, ids: found.length ? found : last.ids });
    });
    if (k === 1) STATES.push({ t: T.clear, q: "", ids: LIST.map((_, i) => i) });
  });
  // When the keyword is found that the first letters stand for.
  const hitAt = T.type[2] + C.typed[2].steps.length * SIXTEENTH + 0.02;
  const stateAt = (t) => { let k = 0; while (k + 1 < STATES.length && STATES[k + 1].t <= t) k++; return k; };
  // The cards make room for each other: one spring per card, worked out from the first key to the last.
  const rowFrom = T.type[0] - 0.1, rowTo = T.go6 + 1.5, rowN = Math.ceil((rowTo - rowFrom) * 240), rowX = LIST.map(() => new Float32Array(rowN));
  LIST.forEach((_, i) => {
    let x = i * STEP, v = 0, was = true;
    for (let n = 0; n < rowN; n++) {
      const st = STATES[stateAt(rowFrom + n / 240)], at = st.ids.indexOf(i);
      if (at < 0) was = false;
      else { const goal = at * STEP; if (!was) { x = goal; v = 0; was = true; } const w = (2 * Math.PI) / 0.26; v += (w * w * (goal - x) - 2 * 0.92 * w * v) / 240; x += v / 240; }
      rowX[i][n] = x;
    }
  });

  // ================================================================ ready: fonts, measures
  const raf = () => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)));
  async function measure() {
    // Where the selection can end: after every letter of the line.
    const node = K.note.text.firstChild, base = K.note.line.getBoundingClientRect(), s = mac.d.s;
    M.steps = [0];
    for (let i = 1; i <= node.length; i++) { const r = document.createRange(); r.setStart(node, 0); r.setEnd(node, i); M.steps.push((r.getBoundingClientRect().right - base.left) / s); }
    const ln = place(K.note.line, mac.screen);
    M.lineW = M.steps[M.steps.length - 1];
    M.text = mac.at(ln.x + M.lineW / 2, ln.cy); M.textEnd = mac.at(ln.x + M.lineW, ln.cy); M.line = ln;
    const dg = place(K.heads.digits, phone.screen);
    M.digits = phone.at(dg.cx, dg.cy);
    M.input = pc.at(L.chat.x + L.chat.w / 2, L.chat.y + L.chat.h - 28);
    M.toast = pc.at(L.toastAt[0] + UI.CODE.w / 2, L.toastAt[1] + UI.CODE.h / 2);
    // Where the pointer clicks: right of the words on the button.
    const go = place(hero.faces.code.ui.go, hero.faces.code.ui.root);
    M.enter = pc.at(L.toastAt[0] + go.x + go.w * 0.93, L.toastAt[1] + go.y + go.h * 0.6);
    M.strip = pc.at(L.strip[0], L.strip[1]);
    const sp = place(K.menu.split, pc.screen);
    M.menu = pc.at(sp.x + 120, sp.cy + 2);
    M.fields = K.form.fields.map((f) => { const p = place(f.box, pc.screen); return { x: p.x, y: p.y, w: p.w, h: p.h, c: pc.at(p.x, p.cy) }; });
    const sb = place(K.home.send, iphone.screen), gb = place(K.home.go, iphone.screen);
    M.dock = iphone.at(sb.x + 30, sb.y + 30); M.go = iphone.at(gb.cx, gb.cy);
    M.folders = K.pad.folders.map((f) => { const p = place(f.root, ipad.screen); return ipad.at(p.x + 38, p.cy); });
    M.first = mac.at(LEFT + CW / 2, mac.d.h - 344 + 57 + CTOP + CH / 2);
    const g = hero.faces.gossip, corner = pc.at(pc.d.w - 12, pc.d.h - 12);
    M.oops = L.oopsAt || [corner[0] - g.w / 2, corner[1] - g.h / 2];
    const pl = place(K.add.plate, mac.screen), mk = place(K.add.mark, mac.screen);
    M.plate = mac.at(pl.cx, pl.cy); M.mark = mac.at(mk.cx, mk.cy); M.markW = mk.w * mac.d.s; M.plateW = pl.w * mac.d.s;
  }

  // ================================================================ the ways
  const Way = {};
  function layWays() {
    const points = L.ways(M), ends = { copy: [mac, pc], code: [phone, pc], photo: [pc, iphone], toMac: [iphone, mac], toPad: [mac, ipad], oops: [ipad, iphone], toPhone: [iphone, phone], slip: [iphone, pc] };
    const inside = (d, [x, y]) => { const [bx, by, bw, bh] = d.frame; return x > bx && x < bx + bw && y > by && y < by + bh; };
    for (const [name, [a, z]] of Object.entries(ends)) {
      const w = way(points[name]);
      // rest: the piece of the track that stays, from the frame of one device to the frame of the other.
      let s0 = 0, s1 = w.length;
      while (s0 < w.length && inside(a, w.at(s0))) s0 += 3;
      while (s1 > s0 && inside(z, w.at(s1))) s1 -= 3;
      w.rest = [s0, s1];
      Way[name] = w;
    }
  }

  // ================================================================ where the clip is
  // Along a way: from t0 to t1, thrown by a hand. back: the other way round.
  const along = (w, t, t0, t1, back, ease = E.throw) => { const u = ease(prog(t, t0, t1)), s = back ? w.length * (1 - u) : w.length * u; return { p: w.at(s), s, u }; };
  // Closed during the way, open at its ends.
  const shut = (t, t0, t1, a = 0.26, z = 0.34) => Math.max(1 - E.out2(prog(t, t0, t0 + a)), E.out2(prog(t, t1 - z * 0.35, t1 + z * 0.65)));

  function heroAt(t) {
    const st = (p, more) => Object.assign({ x: p[0], y: p[1], k: 1, o: 1 }, more);
    if (t < T.c + 0.02) return null;
    // 1. The line of the note
    if (t < T.v + 0.13) {
      const a = along(Way.copy, t, T.go1, T.at1), u = t - T.c - 0.02, hit = t > T.v ? E.in2(prog(t, T.v, T.v + 0.13)) : 0;
      return st(a.p, { face: "clip", o: shut(t, T.go1 - 0.06, T.at1), k: (0.72 + 0.28 * pop(u, 0.26, 0.6)) * (1 - 0.34 * hit) * (1 - 0.16 * prog(t, T.go1, T.go1 + 0.2) * (1 - prog(t, T.at1 - 0.1, T.at1 + 0.2))), y: a.p[1] - 26 * Math.sin(Math.PI * prog(t, T.c, T.go1 + 0.2)) + 6 * hit });
    }
    // 2. The code
    const c0 = T.go2 - 0.3;
    if (t < c0) return null;
    if (t < T.split) {
      if (t < T.at2 + 0.02) {
        const a = along(Way.code, t, T.go2, T.at2 - 0.08), up = pop(t - c0, 0.3, 0.62), over = E.io3(prog(t, T.at2 - 0.34, T.at2));
        return st([lerp(a.p[0], M.toast[0], over), a.p[1]], { face: "code", o: t < T.go2 ? 0 : E.out2(prog(t, T.at2 - 0.16, T.at2 + 0.14)), k: 0.24 + 0.66 * up + 0.1 * over });
      }
      const f1 = hero.faces.code, f2 = hero.faces.done, small = E.out4(prog(t, T.said, T.said + 0.22)), sw = lerp(f1.w, f2.w, small), sh = lerp(f1.h, f2.h, small);
      // The notice stays at the corner of the screen when it gets smaller.
      const at = [M.toast[0] + (f1.w - sw) / 2, M.toast[1] + (f1.h - sh) / 2];
      if (t < T.page - 0.05) return st(at, { face: t < T.said ? "code" : "done", size: [sw, sh], o: E.out2(prog(t, T.at2 - 0.16, T.at2 + 0.14)) });
      // 3. The row of a table
      const u = E.drop(prog(t, T.page - 0.05, T.row + 0.02)), o = Math.max(1 - E.out2(prog(t, T.page - 0.05, T.page + 0.18)), E.out2(prog(t, T.row - 0.16, T.row + 0.16)));
      return st([lerp(at[0], M.strip[0], u), lerp(at[1], M.strip[1], u)], { face: t < T.page + 0.2 ? "done" : "table", o });
    }
    // 4. Down to the iPhone, and the photo
    if (t < T.go4 - 0.18) return null;
    if (t < T.dock + 0.24) {
      const a = along(Way.photo, t, T.go4, T.at4), q = E.in3(prog(t, T.dock, T.dock + 0.24)), up = pop(t - T.go4 + 0.18, 0.3, 0.7);
      return st([lerp(a.p[0], M.dock[0], q), lerp(a.p[1], M.dock[1], E.in2(q))], { face: "photo", o: E.out2(prog(t, T.shot - 0.1, T.shot + 0.16)), k: (0.3 + 0.7 * up) * (1 - 0.94 * q) * lerp(1, L.photoK, prog(t, T.shot - 0.1, T.shot + 0.1)) });
    }
    if (t < T.tap + 0.1) return null;
    if (t < T.at5 + 0.34) {
      const a = along(Way.toMac, t, T.go5, T.at5), q = E.out4(prog(t, T.tap + 0.1, T.go5 + 0.02)), start = Way.toMac.at(0);
      return st(t < T.go5 + 0.02 ? [lerp(M.dock[0], start[0], q), lerp(M.dock[1], start[1], q)] : a.p, { face: t < T.go5 + 0.5 ? "photo" : "pcard", o: t < T.go5 + 0.5 ? 1 - E.out2(prog(t, T.go5 - 0.1, T.go5 + 0.18)) : E.out2(prog(t, T.at5 - 0.12, T.at5 + 0.2)), k: t < T.go5 + 0.5 ? lerp(0.06, 0.78, q) + 0.22 * prog(t, T.go5, T.go5 + 0.2) : 1 });
    }
    // 5. Out of the iPad to the iPhone, with something that should have stayed there
    if (t < T.go7 - 0.2) return null;
    if (t < T.at7 + 0.2) {
      const a = along(Way.oops, t, T.go7, T.at7 - 0.08), q = E.in3(prog(t, T.at7 - 0.12, T.at7 + 0.18));
      return st([lerp(a.p[0], M.dock[0], q), lerp(a.p[1], M.dock[1], q)], { o: 0, k: (0.3 + 0.7 * pop(t - T.go7 + 0.2, 0.3, 0.7)) * (1 - 0.86 * q) });
    }
    if (t < T.tap2 + 0.05) return null;
    if (t < T.undo + 0.12) {
      const a = along(Way.slip, t, T.tap2 + 0.16, T.at8), q = E.out4(prog(t, T.tap2 + 0.05, T.tap2 + 0.24)), s0 = Way.slip.at(0);
      return st(q < 1 ? [lerp(M.dock[0], a.p[0], q), lerp(M.dock[1], a.p[1], q)] : a.p, { face: "gossip", o: E.out2(prog(t, T.toast - 0.12, T.toast + 0.12)), k: lerp(0.1, 1, q) * (t > T.toast ? 1 + 0.03 * Math.sin(Math.min(1, (t - T.toast) / 0.3) * Math.PI) : 1) });
    }
    if (t < T.home) {
      const a = along(Way.slip, t, T.undo + 0.12, T.home, true, E.io3);
      return st(a.p, { face: "gossip", o: 1 - E.out2(prog(t, T.undo + 0.02, T.undo + 0.26)), k: 1.25 - 1.1 * E.in3(prog(t, T.home - 0.2, T.home)) });
    }
    return null;
  }

  // ================================================================ the camera
  let cam = null;
  function setCamera() {
    const P = L.cam, drift = (p, vz = 0.012, vx = 0, vy = 0) => Object.assign({ vz, vx, vy }, p);
    const follow = (z, off = [0, 0]) => (t) => { const h = heroAt(t) || { x: M.text[0], y: M.text[1] }; return { x: h.x + off[0], y: h.y + off[1], z }; };
    cam = camera([
      { t: 0, to: drift(P.note, 0.02), r: 1 },
      // Back while the keys go down, so that the words are there when the line is copied.
      { t: T.cmd - 0.1, to: drift(P.out), r: 0.85, rz: 0.75 },
      { t: T.go1 + 0.1, to: follow(P.way), r: 0.55, rz: 0.75 },
      { t: T.at1 - 0.4, to: drift(P.chat), r: 0.85 },
      { t: T.enter + 0.28, to: drift(P.code), r: 1.0 },
      ...(P.code2 ? [{ t: T.go2 + 0.02, to: drift(P.code2), r: 1.0 }] : []),
      { t: T.page - 0.12, to: drift(P.form), r: 0.95 },
      { t: T.go4 - 0.1, to: follow(P.way), r: 0.5, rz: 0.7 },
      { t: T.at4 - 0.42, to: drift(P.iphone), r: 0.85 },
      ...(P.iphone2 ? [{ t: T.dock - 0.1, to: drift(P.iphone2), r: 0.8 }] : []),
      { t: T.go5 - 0.12, to: follow(P.way), r: 0.5, rz: 0.7 },
      { t: T.at5 - 0.45, to: drift(P.bar), r: 0.85 },
      { t: b(36.2), to: drift(P.found), r: 1.2 },
      { t: T.pick - 0.1, to: drift(Object.assign({}, P.found, { z: P.found.z * 1.02, vz: 0.012 })), r: 1.0 },
      { t: T.go6 - 0.02, to: drift(P.pad), r: 0.95 },
      { t: T.go7 - 0.1, to: follow(P.way), r: 0.5, rz: 0.7 },
      { t: T.at7 - 0.42, to: drift(P.tap), r: 0.85 },
      { t: T.tap2 + 0.1, to: follow(P.way), r: 0.5, rz: 0.65 },
      { t: T.at8 - 0.36, to: drift(P.slide, 0.006), r: 0.75 },
      { t: T.back, to: drift(P.tap), r: 0.72 },
      { t: T.undo + 0.32, to: drift(P.map, 0.004), r: 2.1 },
      { t: T.qr - 0.1, to: drift(P.qr), r: 1.35, dive: true },
      ...(P.ask ? [{ t: T.link + 0.05, to: drift(P.ask), r: 0.95 }] : []),
      { t: T.aside - 0.05, to: drift(P.joined), r: 1.0 },
      { t: T.dive, to: { x: M.mark[0], y: M.mark[1], z: M.fill }, r: 0.8, rz: 1.02, dive: true },
    ], DURATION);
  }

  // ================================================================ hands
  const kCmd = UI.key(K.top, "mac", "⌘", { sub: "command", w: 214 }), kC = UI.key(K.top, "mac", "C"), kCtrl = UI.key(K.top, "win", "Ctrl"), kV = UI.key(K.top, "win", "V"), kEnter = UI.key(K.top, "win", "Enter", { w: 250 }), kTab = UI.key(K.top, "win", "Tab"), kCtrl2 = UI.key(K.top, "win", "Ctrl"), kV2 = UI.key(K.top, "win", "V");
  // Pressed between down and up.
  function press(key, t, x, y, k, downs, from, to) {
    show(key.root, between(t, from, to));
    if (!between(t, from, to)) return;
    let p = 0;
    for (const [d, u] of downs) p = Math.max(p, t < d ? 0 : t < u ? E.out3(prog(t, d - 0.02, d + 0.035)) : 1 - E.out3(prog(t, u, u + 0.1)));
    set(key.root, { transform: move(x, y, k) });
    set(key.face, { transform: "translateY(" + (p * 11).toFixed(2) + "px)", background: p > 0.5 ? "#33353d" : "#26272d" });
  }
  const arrowPc = UI.pointer(K.top, true), beam = UI.pointer(K.top, false), finger = UI.finger(K.top);
  function pointAt(ptr, t, p, k, on, isBeam) { show(ptr.root, on); if (!on) return; set(ptr.root, { transform: move(p[0], p[1], k) }); show(ptr.arrow, !isBeam); show(ptr.beam, !!isBeam); }

  // ================================================================ the new phone
  const fresh = K.makeDevice("fresh", { x: 0, y: 0, s: L.newPhone.s, w: L.newPhone.w, h: L.newPhone.h }, K.top);
  set(fresh.screen, { background: PAPER });
  const camera2 = el("div.cam", {}, fresh.screen), view = el("div", { style: { position: "absolute", left: "0", top: "0", transformOrigin: "0 0" } }, camera2), shot = 262, vy = L.newPhone.eye;
  el("div", { style: Object.assign(UI.box((412 - shot) / 2, vy - shot / 2, shot, shot), { position: "absolute", background: "#fff", borderRadius: "21px" }) }, view, NC_ICONS.brand.qrSite);
  el("div", { style: Object.assign(UI.box(206 - shot * 0.1, vy - shot * 0.1, shot * 0.2, shot * 0.2), { position: "absolute", borderRadius: shot * 0.045 + "px", overflow: "hidden" }) }, view, NC_ICONS.brand.tile);
  el("div", { style: Object.assign(UI.box(0, 0, 412, L.newPhone.head), { position: "absolute", background: "#0b0c0e" }) }, camera2);
  const low = el("div", { style: Object.assign(UI.box(0, L.newPhone.foot, 412, 915 - L.newPhone.foot), { position: "absolute", background: "#0b0c0e" }) }, camera2);
  const shutter = el("div", { style: Object.assign(UI.box(167, 112, 78, 78), { position: "absolute", borderRadius: "50%", boxShadow: "inset 0 0 0 5px #fff, inset 0 0 0 11px #0b0c0e", background: "#fff" }) }, low);
  const corners = [[0, 0], [1, 0], [0, 1], [1, 1]].map(([cx, cy]) => el("div", { style: { position: "absolute", left: "0", top: "0", width: "46px", height: "46px", borderStyle: "solid", borderWidth: (cy ? 0 : 6) + "px " + (cx ? 6 : 0) + "px " + (cy ? 6 : 0) + "px " + (cx ? 0 : 6) + "px", borderRadius: cx ? (cy ? "0 0 16px 0" : "0 16px 0 0") : cy ? "0 0 0 16px" : "16px 0 0 0" } }, camera2));
  const link = el("div.link", { style: { top: vy + 168 + "px", transformOrigin: "50% 50%" } }, camera2);
  icon("m", "public", 20, link); el("span", { text: "ivlis-studio.github.io" }, link);
  const app = UI.droidHome(fresh.screen, C, LIST.slice(0, 9), true), web = UI.pairPage(fresh.screen, C);
  UI.droidStatus(fresh.screen, "2:44", false);
  const scrim = el("div.scrim", {}, fresh.screen), askH = C.ui.pairAsk("").length > 1 ? 372 : 340, ask = UI.pairAsk(fresh.screen, C, UI.box(41, 457 - askH / 2, 330, askH)), joined = UI.paired(fresh.screen, C, UI.box(41, 457 - 124, 330, 248)).root;
  const punch = el("i", { style: { position: "absolute", left: "195px", top: "13px", width: "22px", height: "22px", borderRadius: "50%", background: "#000" } }, fresh.screen), finger2 = UI.finger(K.top);

  // ================================================================ the end
  const end = el("div.end", {}, K.stage), tile = el("div.tile", {}, end), glyph = el("svg", { viewBox: "0 0 1024 1024" }, tile, NC_ICONS.brand.glyph.replace(/^<svg[^>]*>|<\/svg>$/g, ""));
  const eName = el("div.name", { text: C.end.name, style: { left: L.end.name[0] + "px", top: L.end.name[1] + "px", fontSize: L.end.name[2] + "px" } }, end);
  const eLine = el("div.line", { style: { left: L.end.line[0] + "px", top: L.end.line[1] + "px", fontSize: L.end.line[2] + "px" } }, end);
  C.end.line.forEach((t) => el("div", { text: t }, eLine));
  const eFirst = el("div.first", { style: { left: L.end.first[0] + "px", top: L.end.first[1] + "px", fontSize: L.end.first[2] + "px" } }, end);
  (V ? C.end.firstV : C.end.first).forEach((t) => el("div", { text: t }, eFirst));
  const eSmall = el("div.small", { style: { left: L.end.small[0] + "px", top: L.end.small[1] + "px", fontSize: L.end.small[2] + "px" } }, end);
  (V ? C.end.nativeV : C.end.native).forEach((t) => el("div", { text: t }, eSmall));
  const eUrl = el("div.first.url", { text: C.end.url, style: V ? { left: L.end.url[0] + "px", top: L.end.url[1] + "px", fontSize: L.end.url[2] + "px" } : { right: W - L.end.url[0] + "px", top: L.end.url[1] + "px", fontSize: L.end.url[2] + "px" } }, end);

  // The line at the end is as wide as the letters it stands above: from the left edge of one to the right edge of another.
  function fitEnd() {
    const pen = document.createElement("canvas").getContext("2d");
    const ink = (s, size, spacing) => { pen.font = "800 " + size + "px Pretendard"; pen.letterSpacing = (spacing * size).toFixed(3) + "px"; const m = pen.measureText(s); return { l: -m.actualBoundingBoxLeft, r: m.actualBoundingBoxRight, w: m.width }; };
    const [x0, , size] = L.end.name, name = C.end.name;
    if (!L.end.fit) return;
    const i = name.indexOf(L.end.fit[0]), from = x0 + ink(name.slice(0, i), size, -0.055).w + ink(name[i], size, -0.055).l, to = x0 + ink(name, size, -0.055).r;
    const lines = C.end.line.map((s) => ink(s, 100, -0.045)), l = Math.min(...lines.map((m) => m.l)), r = Math.max(...lines.map((m) => m.r)), fs = (100 * (to - from)) / (r - l);
    set(eLine, { fontSize: px(fs), left: px(from - (l * fs) / 100) });
    set(eUrl, { right: px(W - to) });
  }

  // ================================================================ one moment
  let shown = null;
  // Text and focus of a field that is typed into.
  function renderAt(t) {
    t = clamp(t, 0, DURATION);
    const c = cam(t), sx = (x) => W / 2 + (x - c.x) * c.z, sy = (y) => H / 2 + (y - c.y) * c.z;
    set(K.world, { transform: "translate(" + (W / 2 - c.x * c.z).toFixed(3) + "px," + (H / 2 - c.y * c.z).toFixed(3) + "px) scale(" + c.z.toFixed(6) + ")" });
    for (const d of K.all) { const [x, y, w, h] = d.box; show(d.root, sx(x + w) > 0 && sx(x) < W && sy(y + h) > 0 && sy(y) < H); }
    const h = heroAt(t);
    hero.draw(h);

    // ---- the tracks
    const lead = (w, t0, t1, back) => along(w, t, t0, t1, back).s, r = Way;
    {
      const w = r.copy, s = t < T.go1 - 0.05 ? M.lineW * mac.d.s / 2 : lead(w, T.go1, T.at1), trim = E.out3(prog(t, T.v - 0.04, T.v + 0.24)), from = lerp(M.lineW * mac.d.s / 2, w.rest[0], E.io3(prog(t, T.at1 - 0.4, T.at1 + 0.4)));
      w.draw(from, t < T.c ? from : Math.max(from, lerp(s, w.rest[1], trim)));
      const c2 = r.code, q = lead(c2, T.go2, T.at2 - 0.08), z = E.out3(prog(t, T.at2 + 0.02, T.at2 + 0.36));
      c2.draw(lerp(60, c2.rest[0], z), t < T.go2 ? 0 : lerp(q, c2.rest[1], z));
      const lay = (w2, t0, t1, off = 0) => { const z2 = E.out3(prog(t, t1 - 0.05, t1 + 0.24)), s2 = lead(w2, t0, t1); w2.draw(lerp(off, w2.rest[0], z2), t < t0 ? 0 : lerp(s2, w2.rest[1], z2)); };
      lay(r.photo, T.go4, T.at4); lay(r.toMac, T.go5, T.at5); lay(r.oops, T.go7, T.at7 - 0.08); lay(r.toPhone, T.tap2 + 0.16, T.at8);
      const first = T.pads[0] - 0.86, z3 = E.out3(prog(t, first + 0.44, first + 0.74)), pd = r.toPad;
      pd.draw(lerp(0, pd.rest[0], z3), t < first ? 0 : lerp(lead(pd, first, T.pads[0] - 0.2), pd.rest[1], z3));
      show(r.slip.g, false);
    }

    // ---- 1. the note
    const isNote = t < T.at1;
    show(K.note.root, t < T.at5 - 1);
    {
      const u = E.io3(prog(t, T.drag[0], T.drag[1])), n = u >= 1 ? M.steps.length - 1 : Math.round(u * (M.steps.length - 1)), solid = between(t, T.c, T.go1 + 0.35);
      set(K.note.sel, { width: px(M.steps[n]), background: solid ? IRIS : "#cdd2fd" });
      set(K.note.text, { color: solid ? "#fff" : "#1d1d1f" });
      const ex = lerp(M.steps[0], M.lineW, u), wob = 3 * Math.sin(u * 7);
      pointAt(beam, t, mac.at(M.line.x + (t < T.drag[0] ? -2 : ex + 1), M.line.cy + 2 + wob * (1 - u)), 3.1, t < T.go1 + 0.5, true);
      const kx = L.keys.note;
      press(kCmd, t, kx[0], kx[1], 1, [[T.cmd, T.go1 - 0.02]], 0, T.at1);
      press(kC, t, kx[0] + 232, kx[1], 1, [[T.c, T.go1 - 0.06]], 0, T.at1);
    }
    // On the narrow picture they come when the camera does, or they would be cut by its lower edge.
    S.copy.draw(t, V ? T.cmd - 0.06 : 0); S.paste.draw(t, V ? T.go1 + 0.12 : 0);

    // ---- 2. the chat on the PC
    show(K.chat.root, t < T.page - 0.1);
    if (t < T.page) {
      const inBox = between(t, T.v + 0.1, T.enter);
      say(K.chat.text, inBox ? C.clip : "");
      show(K.chat.hint, !inBox);
      set(K.chat.caret, { visibility: inBox || Math.floor(t * 1.8) % 2 === 0 ? "visible" : "hidden" });
      say(K.chat.mine, C.clip);
      const u = pop(t - T.enter, 0.3, 0.66);
      set(K.chat.mine, { visibility: t >= T.enter ? "visible" : "hidden", transform: "translateY(" + ((1 - u) * 46).toFixed(2) + "px)" });
    }
    press(kCtrl, t, L.keys.chat[0], L.keys.chat[1], 1, [[T.ctrl, T.v + 0.16]], 1.8, T.page);
    press(kV, t, L.keys.chat[0] + 202, L.keys.chat[1], 1, [[T.v, T.v + 0.12]], 1.8, T.page);
    press(kEnter, t, L.keys.chat[0] + 404, L.keys.chat[1], 1, [[T.enter, T.enter + 0.12]], 1.8, T.page);

    // ---- 3. the code
    S.code.draw(t, T.go2 - 0.42);
    {
      const u = pop(t - T.sms, 0.42, 0.72), sh = between(t, T.sms, T.sms + 0.34) ? Math.sin((t - T.sms) * 170) * 7 * (1 - prog(t, T.sms, T.sms + 0.34)) : 0;
      set(phone.root, { transform: move(phone.d.x + sh, phone.d.y, phone.d.s) });
      // On the narrow picture the message goes when the code has left it, like such notices do, because it would stand where the buttons of the platforms are.
      const away = V ? E.in3(prog(t, T.at2 - 0.1, T.at2 + 0.2)) : 0;
      set(K.heads.root, { visibility: t >= T.sms && t < T.go7 && away < 1 ? "visible" : "hidden", transform: "translateY(" + ((1 - u + away) * -170).toFixed(2) + "px)" });
      const late = t >= T.go7;
      show(K.droid.root, late); show(K.droidTime, late);
      set(K.heads.sel, { width: "calc(" + (100 * E.out3(prog(t, T.find, T.find + 0.18))).toFixed(1) + "% + 4px)", visibility: t >= T.find ? "visible" : "hidden" });
      const f = hero.faces.code.ui;
      set(f.go, { transform: between(t, T.click - 0.05, T.click + 0.09) ? "scale(0.96)" : "none", background: between(t, T.click - 0.05, T.click + 0.09) ? "#3a48d8" : IRIS });
      const onVerify = t < T.page;
      show(K.verify.root, onVerify); show(K.form.root, !onVerify);
      K.verify.digits.forEach((d, i) => { const on = t >= T.click + 0.06 + i * 0.04; say(d, on ? C.code[i] : ""); mark(d, "on", on); mark(d, "now", i === 0 && !on); });
      set(K.verify.caret, { visibility: t < T.click && Math.floor(t * 1.8) % 2 === 0 ? "visible" : "hidden" });
      const ok = t - T.ok;
      set(K.verify.ok, { visibility: ok >= 0 ? "visible" : "hidden", transform: "translateY(" + ((1 - pop(ok, 0.3, 0.6)) * 14).toFixed(2) + "px)" });
    }

    // ---- 4. the row of the table, cut and pasted
    S.table.draw(t, T.split, 0.1, T.go7);
    {
      show(K.menu.root, between(t, T.menu, T.split));
      mark(K.menu.split, "on", t >= T.split - 0.22);
      const q0 = pc.at(L.queue[0], L.queue[1]), qk = pc.d.s, on = between(t, T.split + 0.12, T.go4 - 0.1), grow = pop(t - T.split - 0.12, 0.34, 0.74), gone = E.in3(prog(t, T.go4 - 0.26, T.go4 - 0.1));
      show(K.queueCard.root, on);
      if (on) set(K.queueCard.root, { transform: move(q0[0] + 156 * qk * (1 - grow * (1 - gone)) , q0[1] + 90 * qk * (1 - grow * (1 - gone)), qk * grow * (1 - 0.8 * gone)) });
      const doneN = T.paste.filter((p) => t >= p + 0.05).length, finished = t >= T.all;
      say(K.queueCard.count, doneN + "/4");
      show(K.queueCard.foot, !finished); show(K.queueCard.done, finished);
      K.queueCard.rows.forEach((row, i) => {
        const done = i < doneN, next = i === doneN, landed = t >= T.split + 0.42 + i * 0.07;
        show(row.n, !done && !next); show(row.play, next); show(row.ok, done); show(row.next, next);
        set(row.root, { background: next ? IRIS : "transparent", color: next ? "#fff" : "#1b1b1b", fontWeight: next ? "600" : "400" });
        set(row.ok, { color: "#16a34a" }); set(row.play, { color: "#fff" });
        set(row.text, { visibility: landed ? "visible" : "hidden", opacity: done ? "0.5" : "1" });
      });
      const widths = hero.faces.table.ui.widths, total = hero.faces.table.ui.w, sk = qk * L.strip[2];
      let left = -total / 2;
      K.cells.forEach((cell, i) => {
        const w0 = widths[i] * sk, x0 = M.strip[0] + (left + widths[i] / 2) * sk; left += widths[i];
        const cut = E.out3(prog(t, T.split, T.split + 0.12)), go = E.drop(prog(t, T.split + 0.1 + i * 0.05, T.split + 0.42 + i * 0.07)), fly = prog(t, T.paste[i], T.paste[i] + 0.15);
        const rowC = [q0[0] + 156 * qk, q0[1] + (42 + 18 + i * 38) * qk], f = M.fields[i];
        const splitting = between(t, T.split, T.split + 0.42 + i * 0.07), pasting = between(t, T.paste[i], T.paste[i] + 0.15);
        show(cell.n, splitting || pasting);
        if (splitting) {
          const w = lerp(w0 - 10 * cut, 296 * qk, go), hh = lerp(52 * sk, 36 * qk, go), x = lerp(x0 + (i - 1.5) * 16 * cut, rowC[0], go), y = lerp(M.strip[1] + 15 * sk, rowC[1], go);
          set(cell.n, { width: px(w), height: px(hh), transform: move(x - w / 2, y - hh / 2), borderRadius: px(lerp(4, 10, go)), background: "#fff", color: "#1b1b1b", boxShadow: "0 0 0 3px rgba(16,17,20,0.13)" });
          set(cell.text, { fontSize: px(lerp(16 * sk, 14 * qk, go)), fontFamily: go < 0.3 ? "var(--apple)" : "var(--win)", transform: "translate(" + lerp(12 * sk, 39 * qk, go).toFixed(1) + "px,-50%)" });
        } else if (pasting) {
          const u = E.io3(fly), w = lerp(296 * qk, f.w * qk, u), hh = lerp(36, f.h, u) * qk, tx = f.c[0] + (f.w * qk) / 2, x = lerp(rowC[0], tx, u), y = lerp(rowC[1], f.c[1], u);
          set(cell.n, { width: px(w), height: px(hh), transform: move(x - w / 2, y - hh / 2), borderRadius: px(12), background: IRIS, color: "#fff", boxShadow: "none" });
          set(cell.text, { fontSize: px(lerp(14, 18, u) * qk), fontFamily: "var(--win)", transform: "translate(" + (lerp(39, 12, u) * qk).toFixed(1) + "px,-50%)" });
        }
      });
      K.form.fields.forEach((f, i) => { const on2 = t >= T.paste[i] + 0.15, now = i === T.tab.filter((p) => t >= p).length; say(f.text, on2 ? C.row[i] : ""); mark(f.box, "now", now); set(f.caret, { visibility: now ? "visible" : "hidden" }); });
      // Ctrl and V, Tab to the next field, Ctrl and V …
      const kx = L.keys.form, { step, k } = L.keys, from1 = T.page - 0.12, to1 = T.go4 + 0.6; // not before the camera leaves: the last one would look in at the upper edge
      press(kTab, t, kx[0], kx[1], k, T.tab.map((p) => [p, p + 0.08]), from1, to1);
      press(kCtrl2, t, kx[0], kx[1] + step, k, T.paste.map((p) => [p - 0.09, p + 0.15]), from1, to1);
      press(kV2, t, kx[0], kx[1] + 2 * step, k, T.paste.map((p) => [p, p + 0.11]), from1, to1);
      // One pointer for the click on the notice and the one in the menu. It comes from the page, left of the notice, and goes up after the click, so that it is not
      // in front of what the notice says then.
      const from = [M.enter[0] - 780, M.enter[1] + 70], rest = [M.enter[0] - 60, M.enter[1] - 210], stripP = [M.strip[0] + 160, M.strip[1] + 30], away = [M.menu[0] + 900, M.menu[1] + 500];
      const p = keys(t, [[T.at2 + 0.15, from], [T.click - 0.1, M.enter, E.io3], [T.click + 0.16, M.enter], [T.said + 0.34, rest, E.io3], [T.page - 0.1, rest], [T.menu - 0.08, stripP, E.io3], [T.menu + 0.02, stripP], [T.split - 0.1, M.menu, E.io3], [T.split + 0.3, M.menu], [T.split + 0.9, away, E.io3]]);
      pointAt(arrowPc, t, p, 3.4 * (between(t, T.click - 0.04, T.click + 0.08) || between(t, T.split - 0.06, T.split + 0.05) ? 0.92 : 1), between(t, T.at2 + 0.15, T.paste[0] - 0.3));
    }

    // ---- 5. the iPhone
    S.photo.draw(t, T.at4 - 0.3, 0.1);
    S.oops.draw(t, b(53.75), 0.15, V ? T.home + 0.05 : Infinity);
    {
      const U = K.home, state = t < T.dock + 0.2 ? "idle" : t < T.tap + 0.06 ? "image" : t < T.at7 + 0.12 ? "idle" : t < T.tap2 + 0.06 ? "text" : "idle", isFresh = state !== "idle";
      for (const n in U.icons) show(U.icons[n], n === state);
      mark(U.send, "fresh", isFresh); mark(U.send, "idle", !isFresh);
      say(U.title, state === "image" ? C.ui.newImage : state === "text" ? C.ui.newText : C.ui.idle);
      say(U.sub, isFresh ? C.ui.tapPaste : C.ui.idleSub);
      const bump = Math.max(...[T.dock + 0.2, T.at7 + 0.12].map((q) => (t >= q ? Math.sin(Math.PI * prog(t, q, q + 0.22)) : 0)));
      set(U.send, { transform: "scale(" + (1 + 0.025 * bump).toFixed(4) + ")" });
      const tapped = Math.max(...[T.tap, T.tap2].map((q) => (between(t, q - 0.03, q + 0.12) ? 1 : 0)));
      set(U.go, { transform: tapped ? "scale(0.94)" : "none", background: tapped ? "#3a48d8" : IRIS });
      const got1 = pop(t - T.tap - 0.16, 0.34, 0.86) * (t >= T.tap + 0.16 ? 1 : 0), got2 = (t >= T.tap2 + 0.16 ? pop(t - T.tap2 - 0.16, 0.34, 0.86) : 0) * (1 - (t >= T.undo + 0.1 ? E.out3(prog(t, T.undo + 0.1, T.undo + 0.34)) : 0));
      set(U.list, { transform: "translateY(" + (73 * (got1 + got2)).toFixed(2) + "px)" });
      show(U.first, got1 > 0.01); set(U.first, { transform: "translateY(" + (73 * got2 - 73 * (1 - got1)).toFixed(2) + "px)" });
      show(U.secret, got2 > 0.01); set(U.secret, { transform: "translateY(" + (-73 * (1 - got2)).toFixed(2) + "px)", background: "#fff" });
      const n1 = between(t, T.tap + 0.2, T.at5), n2 = t >= T.tap2 + 0.2 && t < T.qr, back = t >= T.undo + 0.08;
      show(U.toast, n1 || n2);
      if (n1 || n2) {
        const at = n1 ? T.tap + 0.2 : back ? T.undo + 0.08 : T.tap2 + 0.2;
        say(U.said, back && n2 ? C.ui.takenBack : C.ui.sent(4)); show(U.undo, !(back && n2)); show(U.plane, !(back && n2)); show(U.check, back && n2);
        const w = U.toast.offsetWidth;
        set(U.toast, { left: px((402 - w) / 2), top: "656px", paddingRight: back && n2 ? "16px" : "7px", transform: "translateY(" + ((1 - pop(t - at, 0.32, 0.7)) * 30).toFixed(2) + "px)" });
        const ub = place(U.undo, iphone.screen);
        if (!back) M.undo = iphone.at(ub.cx, ub.cy);
        const hit = between(t, T.undo - 0.03, T.undo + 0.08);
        set(U.undo, { background: hit ? IRIS : "rgba(76,91,245,0.13)", color: hit ? "#fff" : IRIS });
      }
      const f = [[T.tap, M.go], [T.tap2, M.go], [T.undo, M.undoAt]].find(([q]) => between(t, q - 0.5, q + 0.36));
      show(finger.root, !!f);
      if (f) {
        const [q, p] = f, come = E.out3(prog(t, q - 0.5, q - 0.1)), leave = E.in3(prog(t, q + 0.14, q + 0.36)), dn = t < q ? E.out3(prog(t, q - 0.08, q)) : 1 - E.out3(prog(t, q + 0.08, q + 0.2)), off = (1 - come) * 420 + leave * 420;
        set(finger.root, { transform: move(p[0] + off * 0.35, p[1] + off + 12) });
        set(finger.dot, { transform: "scale(" + (1.12 - 0.26 * dn).toFixed(3) + ")" });
        const rp = prog(t, q, q + 0.3);
        set(finger.ring, { opacity: t >= q && rp < 1 ? "1" : "0", transform: "scale(" + (0.9 + 1.0 * E.out3(rp)).toFixed(3) + ")" });
      }
    }

    // ---- 6. the history along the bottom
    {
      const on = between(t, T.bar, b(47)), u = pop(t - T.bar, 0.42, 0.86);
      show(K.bar.root, on);
      const k = stateAt(t), st = STATES[k], q = t < T.type[0] ? "" : st.q;
      S.history.draw(t, T.at5 + 0.05, 0.1, T.type[0]);
      const ran = E.bezierRun(prog(t, T.run, T.stop)), many = Math.max(1, Math.round(C.total * ran));
      S.count.draw(t, T.run, 0, T.type[0]); say(S.count.rows[0], many.toLocaleString("en-US") + C.unit);
      show(K.typed, on && t >= T.type[0] && t < b(46));
      say(K.typedText, q);
      show(K.typedHit, V ? t >= T.type[2] : t >= hitAt); if (V) set(K.typedHit, { visibility: t >= hitAt ? "visible" : "hidden" }); set(K.typedHit, { transform: "translateY(" + (t >= hitAt && t < hitAt + 0.5 ? (1 - spring(t - hitAt, 0.24, 0.6)) * 14 : 0).toFixed(2) + "px)" });
      set(K.typedCaret, { visibility: t - st.t < 0.4 || Math.floor((t - st.t) * 1.8) % 2 === 0 ? "visible" : "hidden" });
      if (on) {
        set(K.bar.root, { transform: "translateY(" + (344 * (1 - u)).toFixed(2) + "px)" });
        say(K.bar.q, q); show(K.bar.hint, !q); set(K.bar.caret, { visibility: "visible" });
        const N = 46, run = t < T.type[0] ? N * STEP * E.bezierRun(prog(t, T.run, T.stop)) : 0, typing = t >= T.type[0];
        const shift = E.out3(prog(t, T.at5 - 0.16, T.at5 + 0.1)), n = clamp(Math.floor((t - rowFrom) * 240), 0, rowN - 1);
        cards.forEach((card, i) => {
          const at = typing ? st.ids.indexOf(i) : i, was = typing && k > 0 ? STATES[k - 1].ids.indexOf(i) >= 0 : true, age = t - st.t;
          const x = LEFT + (typing ? rowX[i][n] : (i - 1 + shift) * STEP - run), out = at < 0 ? (was ? prog(age, 0, 0.09) : 1) : 0, enter = at >= 0 && !was ? E.out3(prog(age, 0, 0.14)) : 1;
          const vis = out < 1 && x > -CW - 30 && x < mac.d.w + 30 && !(i === 0 && t < T.at5 + 0.33);
          show(card.root, vis);
          if (vis) set(card.root, { transform: move(x + (CW / 2) * (1 - (0.94 + 0.06 * enter) * (1 - 0.06 * out)), CTOP + (CH / 2) * (1 - (0.94 + 0.06 * enter) * (1 - 0.06 * out)), (0.94 + 0.06 * enter) * (1 - 0.06 * out)), opacity: (1 - out).toFixed(3), zIndex: at < 0 ? "0" : "1" });
          if (typing && vis && at >= 0 && at < 9) { show(card.num, true); say(card.num, "⌘" + (at + 1)); } else if (!typing) show(card.num, i < 9);
        });
        older.forEach((card, i) => { const x = LEFT + (LIST.length + i) * STEP - run, vis = !typing && x > -CW - 30 && x < mac.d.w + 30; show(card.root, vis); if (vis) set(card.root, { transform: move(x, CTOP) }); });
        mark(cards[24].hit, "hit", typing && k >= STATES.length - C.typed[2].steps.length);
        show(ring, typing || t > T.at5 + 0.33 && run < 1);
        set(ring, { transform: move(LEFT - 6, CTOP - 6) });
        show(picked, between(t, T.pick, T.go6 + 0.1));
        // What has been sorted leaves the row.
      }
    }

    // ---- 7. folders that fill themselves
    S.folders.draw(t, b(42.25), 0.1);
    K.pad.folders.forEach((f, i) => {
      const j = [3, 2, 1, 0].indexOf(i), at = T.pads[j], on = t >= at;
      say(f.count, C.folders[i][1] + (on ? 1 : 0));
      set(f.flash, { opacity: on ? (1 - prog(t, at + 0.12, at + 0.7)).toFixed(3) : "0" });
      set(f.count, { left: 72 + f.name.offsetWidth + 14 + "px", color: on && t < at + 0.7 ? IRIS : "#8a8a8e", transform: on ? "translateY(" + ((1 - pop(t - at, 0.26, 0.5)) * 8).toFixed(2) + "px)" : "none" });
    });
    K.sorted.forEach((clip, j) => {
      const at = T.pads[j], t0 = at - (j ? 0.62 : 0.86), f = M.folders[[3, 2, 1, 0][j]], w = Way.toPad;
      if (!between(t, t0, at + 0.02)) { clip.draw(null); return; }
      const a = along(w, t, t0, at - 0.3, false, E.drop), q = E.in3(prog(t, at - 0.15, at)), rest = [w.points[1][0] + 40, f[1] - 40];
      const y = lerp(a.p[1], rest[1], E.io3(prog(t, at - 0.46, at - 0.28)));
      clip.draw({ x: lerp(a.p[0], f[0], q), y: lerp(y, f[1], q), face: "it", o: E.out2(prog(t, at - 0.46, at - 0.24)), k: lerp(1, 0.1, q) });
    });

    // ---- 8. what should not have been sent
    show(K.slide.root, t >= T.go7);
    plain.forEach((clip, i) => {
      const w = [Way.toMac, Way.oops, Way.toPhone][i];
      if (i === 3) { clip.draw(null); return; }
      const back = i !== 0 && i !== 2, t0 = T.tap2 + 0.16 + i * 0.04;
      if (between(t, t0, T.at8 + 0.1)) { const a = along(w, t, t0, T.at8, i === 1); clip.draw({ x: a.p[0], y: a.p[1], o: 0, k: 1 }); return; }
      const t1 = T.undo + 0.14 + 0.08 * i, t2 = T.home + 0.05 * i;
      if (between(t, T.undo + 0.1, t2)) { const a = along(w, t, t1, t2, i !== 1, E.io3); clip.draw({ x: a.p[0], y: a.p[1], o: 0, k: 1.25 - 1.1 * E.in3(prog(t, t2 - 0.2, t2)) }); return; }
      clip.draw(null);
    });

    // ---- 9. the whole floor
    show(K.zoneNames, t >= (V ? T.map[0] : T.undo) && t < T.dive);
    S.map.draw(t, T.map, 0, T.qr + 0.9); S.mapSub.draw(t, T.sub, S.mapSub.rows.length > 2 ? 0.15 : 0.3, T.qr + 0.9);
    K.runs.forEach((run) => {
      const [w, from, dur, back] = run.plan;
      if (!between(t, from, from + dur)) { run.clip.draw(null); return; }
      const wy = Way[w], u = E.io3(prog(t, from, from + dur)), s = lerp(wy.rest[0] - 190, wy.rest[1] + 190, back ? 1 - u : u), p = wy.at(s), small = Math.min(1, prog(t, from, from + 0.14), 1 - prog(t, from + dur - 0.14, from + dur));
      run.clip.draw({ x: p[0], y: p[1], o: 0, k: 1.35 * (0.25 + 0.75 * small) });
    });

    // ---- 10. one code
    show(K.add.root, t >= T.home);
    S.qr.draw(t, V ? T.qr + 0.3 : T.home, 0);
    {
      const on = t >= T.phoneIn - 0.3 && t < T.full + 0.1;
      show(fresh.root, on);
      if (on) {
        const s = L.newPhone.s, up = E.out4(prog(t, T.phoneIn - 0.3, T.phoneIn + 0.42)), aside = E.drop(prog(t, T.aside, T.aside + 0.62)), x = M.plate[0] - 206 * s + L.aside[0] * aside, y0 = M.plate[1] - vy * s, y = lerp(y0 + 2200, y0, up) + L.aside[1] * aside;
        set(fresh.root, { transform: move(x, y, s) });
        const isCam = t < T.web + 0.24, isApp = t >= T.ask, isIn = t >= T.joined, opened = between(t, T.open, T.open + 0.12);
        show(camera2, isCam); show(web.root, t >= T.web && !isApp); show(app.root, isApp); show(scrim, isApp && t < T.pour); show(ask.root, isApp && !isIn);
        set(web.root, { transform: "translateY(" + (915 * (1 - E.out4(prog(t, T.web, T.web + 0.24)))).toFixed(1) + "px)" });
        set(web.open, { transform: opened ? "scale(0.97)" : "none", background: opened ? "#3a48d8" : IRIS }); show(joined, isIn && t < T.pour);
        show(app.chip, isIn); show(app.alone, !isIn); show(app.none, !isIn); show(app.get, t >= T.pour);
        const on3 = E.out3(prog(t, T.sw, T.sw + 0.14)), au = pop(t - T.ask, 0.3, 0.7);
        set(ask.root, { transform: "scale(" + (0.86 + 0.14 * au).toFixed(4) + ")" });
        set(ask.sw, { background: on3 > 0.5 ? IRIS : "#e2e2ec", boxShadow: "inset 0 0 0 2px " + (on3 > 0.5 ? IRIS : "#767783") });
        set(ask.knob, { transform: "translateX(" + (20 * on3).toFixed(2) + "px) scale(" + (1 + 0.5 * on3).toFixed(3) + ")", background: on3 > 0.5 ? "#fff" : "#767783" });
        set(ask.yes, { opacity: between(t, T.yes, T.yes + 0.1) ? "0.5" : "1" });
        set(fresh.screen, { background: isCam ? PAPER : "#f8f8ff" });
        // The hand that holds it comes to rest.
        const rest = 1 - E.out3(prog(t, T.phoneIn + 0.1, T.lock)), vk = lerp(1, 0.86, rest), dx = 34 * rest, dy = -46 * rest;
        set(view, { transform: "translate(" + (206 * (1 - vk) + dx).toFixed(2) + "px," + (vy * (1 - vk) + dy).toFixed(2) + "px) scale(" + vk.toFixed(4) + ")" });
        const lock = pop(t - T.lock, 0.26, 0.6) * (t >= T.lock ? 1 : 0), half = lerp(188, shot / 2 + 17, lock);
        corners.forEach((n, i) => { const cx = i % 2 ? 1 : -1, cy = i > 1 ? 1 : -1; set(n, { transform: move(206 + cx * half - (cx > 0 ? 46 : 0), vy + cy * half - (cy > 0 ? 46 : 0)), borderColor: t >= T.lock ? IRIS : INK }); });
        set(link, { visibility: t >= T.lock + 0.12 ? "visible" : "hidden", transform: "translateX(-50%) scale(" + (t >= T.link && t < T.link + 0.12 ? 0.94 : 0.8 + 0.2 * pop(t - T.lock - 0.12, 0.28, 0.6)).toFixed(3) + ")", background: t >= T.link ? IRIS : "#fff", color: t >= T.link ? "#fff" : "#1a1b21" });
        const ju = pop(t - T.joined, 0.3, 0.62), jo = E.in3(prog(t, T.pour - 0.12, T.pour));
        set(joined, { transform: "scale(" + ((0.86 + 0.14 * ju) * (1 - 0.14 * jo)).toFixed(4) + ")" });
        const u = E.io3(prog(t, T.pour, T.poured)), n = Math.round(C.total * u), fmt = n.toLocaleString("en-US");
        say(app.label, u >= 1 ? C.ui.got : C.ui.getting(fmt, C.total.toLocaleString("en-US")));
        set(app.rail, { width: (100 * u).toFixed(2) + "%" });
        // One finger does all four: the link, the button on the page, the switch and the answer.
        const lp = [x + 206 * s, y0 + (vy + 190) * s], [op, sp, yp] = M.taps2.map((p) => [x + p[0] * s, y0 + p[1] * s]), out2 = [lp[0] + 260, lp[1] + 1100], hits = [T.link, T.open, T.sw, T.yes], seen = between(t, T.link - 0.4, T.yes + 0.36);
        show(finger2.root, seen);
        if (seen) {
          const p = keys(t, [[T.link - 0.4, out2], [T.link - 0.05, lp, E.out3], [T.link + 0.1, lp], [T.open - 0.08, op, E.io3], [T.open + 0.1, op], [T.sw - 0.06, sp, E.io3], [T.sw + 0.08, sp], [T.yes - 0.06, yp, E.io3], [T.yes + 0.1, yp], [T.yes + 0.36, out2, E.in3]]);
          const dn = Math.max(...hits.map((q) => (t < q ? E.out3(prog(t, q - 0.07, q)) : 1 - E.out3(prog(t, q + 0.06, q + 0.16))))), hit = hits.find((q) => between(t, q, q + 0.28));
          set(finger2.root, { transform: move(p[0], p[1] + 10, 0.9) });
          set(finger2.dot, { transform: "scale(" + (1.12 - 0.26 * dn).toFixed(3) + ")" });
          set(finger2.ring, { opacity: hit == null ? "0" : "1", transform: "scale(" + (hit == null ? 1 : 0.9 + 1.0 * E.out3(prog(t, hit, hit + 0.28))).toFixed(3) + ")" });
        }
        app.rows.forEach((r, i) => { const at = T.pour + 0.08 + i * SIXTEENTH * 0.62, v = pop(t - at, 0.34, 0.74); set(r, { visibility: t >= at ? "visible" : "hidden", transform: "translateY(" + ((1 - v) * 150).toFixed(1) + "px)" }); });
      }
    }

    // ---- 11. the icon
    const isEnd = t >= T.full;
    show(end, isEnd);
    if (isEnd) {
      const [ex, ey, ew] = L.end.tile, u = spring(t - T.end + 0.02, 0.62, 0.86) * (t >= T.end - 0.02 ? 1 : 0), c0 = cam(T.full), big = M.markW * c0.z, bx = sxAt(c0, M.mark[0]) - big / 2, by = syAt(c0, M.mark[1]) - big / 2;
      // Still going in until the beat, then out to its place.
      const push = 1 + 0.05 * E.out2(prog(t, T.full, T.end)), w = lerp(big * push, ew, u), x = lerp(bx - (big * (push - 1)) / 2, ex, u), y = lerp(by - (big * (push - 1)) / 2, ey, u);
      set(tile, { width: px(w), height: px(w), transform: move(x, y), borderRadius: px(w * 0.225) });
      set(glyph, { width: px(w), height: px(w) });
      const st = (n, at, d = 0.1) => { const q = t - at; set(n, { visibility: q >= 0 ? "visible" : "hidden", transform: q > 0.6 || q < 0 ? "none" : "translateY(" + ((1 - spring(q, 0.26, 0.62)) * d * 100).toFixed(2) + "px)" }); };
      st(eName, b(76), 0.12); [...eLine.children].forEach((n, i) => st(n, b(77) + i * b(0.5), 0.12)); st(eFirst, b(78), 0.08); st(eUrl, b(78), 0.08); st(eSmall, b(78) + 0.1, 0.06);
    }
  }
  const sxAt = (c, x) => W / 2 + (x - c.x) * c.z, syAt = (c, y) => H / 2 + (y - c.y) * c.z;
  E.bezierRun = F.bezier(0.55, 0, 0.3, 1);

  // ================================================================ getting ready
  const card15 = (i) => ({ w: 242 * 1.75, h: 258 * 1.75, r: 17 * 1.75, s: 1.75, make: (p) => UI.card(p, C, LIST[i], { n: "" }), lines: [[50, 140, 320, 40], [50, 210, 320, 40], [50, 280, 200, 40]] });
  K.sorted = [0, 8, 4, 24].map((i) => Clip({ it: card15(i) }));
  const runs = [["copy", 0, 1.3], ["toMac", 0.35, 1.5], ["photo", 0.6, 1.6], ["oops", 1.0, 1.4, true], ["toPhone", 1.3, 1.5], ["toPad", 1.5, 0.8], ["code", 1.7, 0.6], ["copy", 1.9, 1.3, true], ["photo", 2.4, 1.6, true], ["toMac", 2.7, 1.5, true], ["oops", 3.1, 1.4], ["toPhone", 3.3, 1.5, true]];
  K.runs = runs.map(([w, at, d, back]) => ({ plan: [w, T.map[0] - 0.2 + at, d, back], clip: Clip() }));

  window.ready = (async () => {
    const faces = ["800 64px Pretendard", "700 64px Pretendard", "600 64px Pretendard", "500 64px Pretendard", "400 16px 'Segoe UI W'", "600 16px 'Segoe UI W'", "400 16px 'Malgun W'", "600 16px 'Malgun W'", "600 16px 'Malgun S'", "400 16px 'Roboto A'", "500 16px 'Roboto A'"];
    await Promise.all(faces.map((f) => document.fonts.load(f, "가A1").catch(() => null)));
    await document.fonts.ready;
    const urls = new Set([...document.querySelectorAll(".sym")].map((n) => "/assets/symbols/" + n.dataset.symbol + ".png"));
    await Promise.all([...urls].map((u) => new Promise((r) => { const im = new Image(); im.onload = r; im.onerror = () => { console.error("no symbol", u); r(); }; im.src = u; })));
    set(K.world, { transform: "none" });
    await raf();
    await measure();
    layWays();
    fitEnd();
    M.fill = (V ? 3400 : 2600) / M.markW;
    // Where "Take back" stands is only known with the notice on the screen.
    show(K.home.toast, true); show(K.home.undo, true); show(K.home.check, false); say(K.home.said, C.ui.sent(4)); set(K.home.toast, { left: "0px", top: "656px", paddingRight: "7px" });
    const w = K.home.toast.offsetWidth; set(K.home.toast, { left: px((402 - w) / 2) });
    const ub = place(K.home.undo, iphone.screen); M.undoAt = iphone.at(ub.cx, ub.cy);
    for (const n of [fresh.root, web.root, ask.root]) show(n, true);
    M.taps2 = [web.open, ask.sw, ask.yes].map((n) => { const p = place(n, fresh.screen); return [p.cx, p.cy]; });
    setCamera();
    Object.assign(window, { AUDIO_EVENTS: makeCues(TAKE), MOTION_SPEED: makeSpeed(TAKE) });
    for (let t = 0.3; t < DURATION; t += 0.7) { renderAt(t); await raf(); }
    renderAt(0);
    await raf();
  })();
  window.renderAt = renderAt;
  window.DURATION = DURATION;
  window.MUSIC = { bpm: 100, pickup: 3, beats: 83 };
  const TAKE = (window.TAKE = { M, Way, heroAt, cam: (t) => cam(t), STATES, hitAt });
})();

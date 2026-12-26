// What can be heard, taken from what can be seen: every sound has the time and the place on the screen of the thing that makes it.
// render.mjs --events writes the list for audio/score.py. Also how fast the picture moves, for the shutter.
window.makeCues = function (TAKE) {
  const { clamp, prog, E } = F, K = FILM, { T, C, b, SIXTEENTH, W, H, DURATION, mac, pc, ipad, phone, iphone } = K, { M, STATES } = TAKE, out = [];
  const cue = (name, t, more) => out.push(Object.assign({ name, t: Math.round(t * 1e4) / 1e4 }, more));
  // Left and right as on the screen, but never all the way.
  const pan = (p, t) => { const c = TAKE.cam(t); return Math.round(clamp(((p[0] - c.x) * c.z) / (W / 2), -1, 1) * 62) / 100; };
  const at = (name, t, p, more) => cue(name, t, Object.assign({ pan: pan(p, t) }, more));
  const sign = (t, p, n = 2, step = 0.1) => { for (let i = 0; i < n; i++) at("stamp", t + i * step, p, { i }); };
  const fly = (t0, t1, more) => cue("fly", t0, Object.assign({ to: t1 }, more));
  // The moments at which something that moves with an ease passes n equal steps.
  const steps = (t0, t1, n, ease) => { const times = []; let k = 1; for (let t = t0; t <= t1 + 0.002 && k <= n; t += 0.001) while (k <= n && ease(prog(t, t0, t1)) >= k / n - 1e-6) { times.push(t); k++; } return times; };

  // 1. The note, the chat
  const keysAt = K.L.keys;
  steps(T.drag[0], T.drag[1], M.steps.length - 1, E.io3).forEach((t, i) => at("letter", t, mac.at(M.line.x + M.steps[i + 1], M.line.cy), { i }));
  at("key", T.cmd, keysAt.note, { big: true, up: T.go1 - 0.02 }); at("key", T.c, keysAt.note, { up: T.go1 - 0.06 });
  at("lift", T.c + 0.02, M.text);
  fly(T.go1, T.at1); at("arrive", T.at1, M.input);
  at("key", T.ctrl, keysAt.chat, { big: true, up: T.v + 0.16 }); at("key", T.v, keysAt.chat, { up: T.v + 0.12 });
  at("paste", T.v + 0.1, M.input); at("key", T.enter, keysAt.chat, { up: T.enter + 0.12 }); at("bubble", T.enter + 0.03, M.input);
  // 2. The code. The notice, the click on it and the digits are heard from where they were mixed, between the page and the notice, and not from the pointer at its right end.
  const notice = pc.at(893, 488), page = pc.at(document.documentElement.lang === "en" ? 836 : 840, 532);
  at("buzz", T.sms, M.digits); at("mark", T.find, M.digits); at("lift", T.go2 - 0.28, M.digits); sign(T.go2 - 0.42, [M.digits[0] - 1200, 0]);
  fly(T.go2, T.at2, { short: true }); at("arrive", T.at2, notice);
  at("click", T.click, page);
  for (let i = 0; i < 6; i++) at("digit", T.click + 0.06 + i * 0.04, page, { i });
  at("ok", T.ok, page);
  // 3. The table
  fly(T.page - 0.05, T.row, { short: true }); at("click", T.menu, M.menu, { right: true }); at("click", T.split - 0.02, M.menu); at("snip", T.split, M.strip); sign(T.split, M.strip);
  for (let i = 0; i < 4; i++) at("card", T.split + 0.42 + i * 0.07, M.strip, { i });
  T.tab.forEach((t) => at("key", t, keysAt.form, { up: t + 0.08, soft: true }));
  T.paste.forEach((t, i) => { at("key", t - 0.09, keysAt.form, { big: true, soft: true, up: t + 0.15 }); at("key", t, keysAt.form, { up: t + 0.11 }); at("drop", t + 0.15, M.fields[i].c, { i }); });
  at("ok", T.all, M.strip);
  // 4. The photo
  at("lift", T.go4 - 0.18, M.strip); fly(T.go4, T.at4, { tunnel: true }); sign(T.at4 - 0.3, [M.dock[0] - 600, 0]); at("arrive", T.at4, M.dock); at("open", T.shot - 0.08, M.dock); at("dock", T.dock + 0.22, M.dock);
  at("tap", T.tap, M.go); at("sent", T.tap + 0.2, M.go); fly(T.go5, T.at5, { long: true });
  // 5. The history
  at("drawer", T.bar, M.first); at("arrive", T.at5, M.first); sign(T.at5 + 0.05, M.first);
  const run = steps(T.run, T.stop, 46, E.bezierRun);
  run.forEach((t, i) => cue("riffle", t, { i, n: run.length, gap: Math.round(((run[i + 1] || t + 0.2) - t) * 1e4) / 1e4 }));
  const field = mac.at(120, 330);
  STATES.forEach((s, i) => { if (!i) return; const was = STATES[i - 1]; if (s.q === was.q) return; at("type", s.t, field, { space: s.q.length > was.q.length && s.q.endsWith(" "), clear: !s.q, i }); });
  at("found", TAKE.hitAt, field); at("type", T.pick, field, { enter: true, i: 0 }); at("ok", T.pick + 0.03, M.first);
  // 6. The folders
  sign(b(42.25), ipad.at(-250, 300));
  T.pads.forEach((t, i) => { fly(t - (i ? 0.5 : 0.8), t - 0.1, { short: true, soft: true }); at("file", t, M.folders[3 - i], { i }); });
  // 7. What should not have been sent, and how it comes back
  fly(T.go7, T.at7, { tunnel: true }); at("dock", T.at7 + 0.12, M.dock); at("tap", T.tap2, M.go); at("sent", T.tap2 + 0.2, M.go);
  fly(T.tap2 + 0.16, T.at8, { long: true, wide: true }); at("notice", T.toast, M.oops);
  fly(T.back - 0.05, T.back + 0.5, { short: true }); cue("heart", b(53.5)); cue("heart", b(54.25)); sign(b(53.75), [M.undoAt[0] + 900, 0], 2, 0.15);
  at("tap", T.undo, M.undoAt); at("taken", T.undo + 0.08, M.undoAt); cue("rewind", T.undo + 0.12, { to: T.home });
  for (let i = 0; i < 3; i++) cue("home", T.home + 0.05 * i, { i, pan: [-0.35, 0.35, 0][i] });
  // 8. The floor
  T.map.forEach((t, i) => cue("word", t, { i })); cue("stamp", T.sub, { i: 0, pan: 0 });
  K.runs.forEach((r, i) => { const [w, from, dur, back] = r.plan, wy = TAKE.Way[w], mid = wy.at(wy.length * (back ? 0.75 : 0.25)); if (from > T.map[0] - 0.1) at("run", from + 0.12, mid, { i, dur }); });
  // 9. One code
  fly(T.qr, T.qr + 0.75, { long: true }); fly(T.phoneIn - 0.3, T.phoneIn + 0.1, { short: true }); at("focus", T.lock, M.plate); at("tap", T.link, M.plate); at("open", T.web, M.plate); at("tap", T.open, M.plate); at("notch", T.ask, M.plate); at("tap", T.sw, M.plate); at("notch", T.sw + 0.06, M.plate, { up: true }); at("tap", T.yes, M.plate); at("arrive", T.joined, M.plate); fly(T.aside, T.aside + 0.45, { short: true });
  for (let i = 0; i < 9; i++) at("row", T.pour + 0.08 + i * SIXTEENTH * 0.62, M.plate, { i });
  cue("count", T.pour, { to: T.poured }); cue("ok", T.poured, { pan: 0.2 }); cue("dive", T.dive, { to: T.end });
  // 10. The end
  cue("logo", T.end); cue("word", b(76), { i: 3 }); cue("stamp", b(77), { i: 0, pan: 0.3 }); cue("stamp", b(77.5), { i: 1, pan: 0.3 }); cue("stamp", b(78), { i: 0, pan: -0.3, soft: true });
  return out.sort((x, y) => x.t - y.t);
};

// The speed of the picture in pixels per second, for every 1/60 s: how far the floor goes past, how much the zoom pulls at the edges, and how
// fast the clip crosses the screen.
window.makeSpeed = function (TAKE) {
  const { W, H, DURATION } = FILM, out = [], h = 1 / 240, edge = Math.hypot(W, H) * 0.4;
  const on = (t) => { const c = TAKE.cam(t), p = TAKE.heroAt(t); return p ? [(p.x - c.x) * c.z, (p.y - c.y) * c.z] : null; };
  for (let i = 0; i <= DURATION * 60; i++) {
    const t = i / 60, a = TAKE.cam(t - h), c = TAKE.cam(t + h), z = (a.z + c.z) / 2, p = on(t - h), q = on(t + h);
    const floor = (Math.hypot(c.x - a.x, c.y - a.y) * z) / (2 * h), zoom = (Math.abs(Math.log(c.z / a.z)) * edge) / (2 * h), clip = p && q ? Math.hypot(q[0] - p[0], q[1] - p[1]) / (2 * h) : 0;
    out.push(Math.round(Math.max(floor + zoom * 0.5, zoom, clip)));
  }
  return out;
};

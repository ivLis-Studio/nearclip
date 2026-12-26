// Time, motion and DOM helpers of the film. Whatever the stage shows is a function of the time t, so every frame can be drawn on its own
// and in any order. What follows something else (the camera, cards that make room) is worked out once at the start, in steps of 1/240 s.
(function () {
  const clamp = (x, a = 0, b = 1) => Math.min(b, Math.max(a, x));
  const lerp = (a, b, u) => a + (b - a) * u;
  const prog = (t, a, b) => (b <= a ? (t >= b ? 1 : 0) : clamp((t - a) / (b - a)));

  const E = {
    linear: (x) => x,
    in2: (x) => x * x,
    out2: (x) => 1 - (1 - x) * (1 - x),
    in3: (x) => x * x * x,
    out3: (x) => 1 - Math.pow(1 - x, 3),
    io3: (x) => (x < 0.5 ? 4 * x * x * x : 1 - Math.pow(-2 * x + 2, 3) / 2),
    out4: (x) => 1 - Math.pow(1 - x, 4),
    out5: (x) => 1 - Math.pow(1 - x, 5),
    io5: (x) => (x < 0.5 ? 16 * x * x * x * x * x : 1 - Math.pow(-2 * x + 2, 5) / 2),
    outExpo: (x) => (x >= 1 ? 1 : 1 - Math.pow(2, -10 * x)),
  };
  // cubic-bezier(x1, y1, x2, y2), as in CSS.
  function bezier(x1, y1, x2, y2) {
    const at = (a, b, u) => ((1 - 3 * b + 3 * a) * u + (3 * b - 6 * a)) * u * u + 3 * a * u;
    return (x) => {
      if (x <= 0 || x >= 1) return clamp(x);
      let lo = 0, hi = 1, u = x;
      for (let i = 0; i < 30; i++) { const v = at(x1, x2, u); if (Math.abs(v - x) < 1e-5) break; if (v < x) lo = u; else hi = u; u = (lo + hi) / 2; }
      return at(y1, y2, u);
    };
  }
  // What a hand throws: fast from the first moment, and it takes its time to arrive.
  E.throw = bezier(0.36, 0.02, 0.12, 1);
  E.drop = bezier(0.5, 0, 0.2, 1);

  // From 0 to 1 like a spring that is let go at t = 0. response in seconds, damping 1 is without a swing.
  function spring(t, response = 0.35, damping = 0.8) {
    if (t <= 0) return 0;
    const w = (2 * Math.PI) / response;
    if (damping < 1) {
      const wd = w * Math.sqrt(1 - damping * damping);
      return 1 - Math.exp(-damping * w * t) * (Math.cos(wd * t) + ((damping * w) / wd) * Math.sin(wd * t));
    }
    return 1 - Math.exp(-w * t) * (1 + w * t);
  }

  // Keys [[t, value, ease?], …]: the ease is the one of the way to that key. Values can be lists.
  function keys(t, list) {
    if (t <= list[0][0]) return list[0][1];
    for (let i = 1; i < list.length; i++) {
      const [t1, v1, ease] = list[i], [t0, v0] = list[i - 1];
      if (t <= t1) {
        const u = (ease || E.io3)(prog(t, t0, t1));
        return Array.isArray(v0) ? v0.map((a, j) => lerp(a, v1[j], u)) : lerp(v0, v1, u);
      }
    }
    return list[list.length - 1][1];
  }

  const STEP = 1 / 240;
  // A value that follows target(t) like a spring, from t0 to t1. Returns a function of t.
  function track(t0, t1, target, response = 0.3, damping = 0.9) {
    const n = Math.ceil((t1 - t0) / STEP) + 2, out = new Float64Array(n), w = (2 * Math.PI) / response;
    let x = target(t0), v = 0;
    for (let i = 0; i < n; i++) {
      out[i] = x;
      const a = w * w * (target(t0 + i * STEP) - x) - 2 * damping * w * v;
      v += a * STEP;
      x += v * STEP;
    }
    return (t) => {
      const f = clamp((t - t0) / STEP, 0, n - 1.001), i = Math.floor(f);
      return lerp(out[i], out[i + 1], f - i);
    };
  }

  // The camera: one spring from beginning to end, so it never cuts and never stops dead. A cue says from when on it wants to be where:
  //   { t, to: pose or (t) => pose, r: response, rz: response of the zoom, d: damping, ff: how much it knows of the speed of what it follows, dive: true }
  // A pose is the point in the middle and the zoom, { x, y, z }, and may drift: { vx, vy, vz } per second.
  // dive: the zoom goes in on a point, so what counts is how far that point is from the middle on the screen.
  function camera(cues, duration) {
    const n = Math.ceil(duration / STEP) + 2, X = new Float64Array(n), Y = new Float64Array(n), L = new Float64Array(n);
    const want = (cue, t) => {
      const p = typeof cue.to === "function" ? cue.to(t) : cue.to, dt = t - cue.t;
      return { x: p.x + (p.vx || 0) * dt, y: p.y + (p.vy || 0) * dt, l: Math.log(p.z) + (p.vz || 0) * dt };
    };
    let k = 0, first = want(cues[0], cues[0].t), x = first.x, y = first.y, l = first.l, vx = 0, vy = 0, vl = 0, o = null;
    for (let i = 0; i < n; i++) {
      const t = i * STEP;
      while (k + 1 < cues.length && cues[k + 1].t <= t) { k++; o = null; }
      const cue = cues[k], w = (2 * Math.PI) / (cue.r || 0.9), wz = (2 * Math.PI) / (cue.rz || cue.r || 0.9), d = cue.d || 1, g = want(cue, t);
      const ff = typeof cue.to === "function" ? (cue.ff == null ? 0.9 : cue.ff) / STEP : 0, was = ff ? want(cue, Math.max(cue.t, t - STEP)) : g;
      X[i] = x; Y[i] = y; L[i] = l;
      vl += (wz * wz * (g.l - l) - 2 * d * wz * vl) * STEP;
      l += vl * STEP;
      if (cue.dive) {
        const m = Math.exp(Math.min(l, g.l));
        if (!o) o = { x: (g.x - x) * m, y: (g.y - y) * m, vx: -vx * m, vy: -vy * m };
        for (const a of ["x", "y"]) { o["v" + a] += (-w * w * o[a] - 2 * d * w * o["v" + a]) * STEP; o[a] += o["v" + a] * STEP; }
        const nx = g.x - o.x / m, ny = g.y - o.y / m;
        vx = (nx - x) / STEP; vy = (ny - y) / STEP; x = nx; y = ny;
      } else {
        vx += (w * w * (g.x - x) + 2 * d * w * (ff * (g.x - was.x) - vx)) * STEP; x += vx * STEP;
        vy += (w * w * (g.y - y) + 2 * d * w * (ff * (g.y - was.y) - vy)) * STEP; y += vy * STEP;
      }
    }
    return (t) => {
      const f = clamp(t / STEP, 0, n - 1.001), i = Math.floor(f), u = f - i;
      return { x: lerp(X[i], X[i + 1], u), y: lerp(Y[i], Y[i + 1], u), z: Math.exp(lerp(L[i], L[i + 1], u)) };
    };
  }

  // A way over the stage: straight pieces with rounded corners. at(s) is the point s units after its beginning.
  function path(points, radius = 90) {
    const segs = [];
    let at = points[0], d = "M" + at[0] + " " + at[1], length = 0;
    const line = (to) => {
      const len = Math.hypot(to[0] - at[0], to[1] - at[1]);
      if (len > 0.01) segs.push({ from: at, to, len });
      length += len; at = to; d += "L" + to[0] + " " + to[1];
    };
    for (let i = 1; i < points.length - 1; i++) {
      const p = points[i], a = points[i - 1], b = points[i + 1];
      const la = Math.hypot(p[0] - a[0], p[1] - a[1]), lb = Math.hypot(b[0] - p[0], b[1] - p[1]), r = Math.min(radius, la / 2, lb / 2);
      const u = [(p[0] - a[0]) / la, (p[1] - a[1]) / la], v = [(b[0] - p[0]) / lb, (b[1] - p[1]) / lb];
      const from = [p[0] - u[0] * r, p[1] - u[1] * r], to = [p[0] + v[0] * r, p[1] + v[1] * r];
      line(from);
      const c = [from[0] + v[0] * r, from[1] + v[1] * r], turn = u[0] * v[1] - u[1] * v[0] > 0 ? 1 : -1, a0 = Math.atan2(from[1] - c[1], from[0] - c[0]);
      segs.push({ c, r, a0, turn, len: (Math.PI / 2) * r });
      length += (Math.PI / 2) * r; at = to;
      d += "A" + r + " " + r + " 0 0 " + (turn > 0 ? 1 : 0) + " " + to[0] + " " + to[1];
    }
    line(points[points.length - 1]);
    return {
      d, length, points,
      at(s) {
        s = clamp(s, 0, length);
        for (const g of segs) {
          if (s > g.len + 1e-6) { s -= g.len; continue; }
          const u = g.len ? s / g.len : 0;
          if (g.c) { const a = g.a0 + g.turn * u * Math.PI / 2; return [g.c[0] + g.r * Math.cos(a), g.c[1] + g.r * Math.sin(a)]; }
          return [lerp(g.from[0], g.to[0], u), lerp(g.from[1], g.to[1], u)];
        }
        return points[points.length - 1];
      },
    };
  }

  const NS = "http://www.w3.org/2000/svg";
  const SVG = new Set(["svg", "path", "g", "circle", "rect", "defs", "clipPath", "mask", "line", "text"]);
  // el("div.a.b", { text, style, … }, parent, html)
  function el(spec, attrs, parent, html) {
    const [tag, ...names] = spec.split("."), node = SVG.has(tag) ? document.createElementNS(NS, tag) : document.createElement(tag || "div");
    if (names.length) node.setAttribute("class", names.join(" "));
    for (const [k, v] of Object.entries(attrs || {})) {
      if (k === "style") for (const [p, x] of Object.entries(v)) { if (p.startsWith("--")) node.style.setProperty(p, x); else node.style[p] = typeof x === "number" ? x + "px" : x; }
      else if (k === "text") node.textContent = v;
      else node.setAttribute(k, v);
    }
    if (html !== undefined) node.innerHTML = html;
    if (parent) parent.appendChild(node);
    return node;
  }
  // Writes only what has changed.
  function set(node, styles) {
    const old = node.__s || (node.__s = {});
    for (const k in styles) {
      const v = styles[k];
      if (old[k] === v) continue;
      old[k] = v;
      if (k.startsWith("--")) node.style.setProperty(k, v); else node.style[k] = v;
    }
  }
  const show = (node, on) => set(node, { display: on ? "" : "none" });
  function say(node, text) { if (node.__t !== text) { node.__t = text; node.textContent = text; } }
  function mark(node, name, on) { const k = "__c" + name; if (node[k] !== on) { node[k] = on; node.classList.toggle(name, !!on); } }
  function attr(node, name, value) { const k = "__a" + name; if (node[k] !== value) { node[k] = value; node.setAttribute(name, value); } }
  const px = (n) => n.toFixed(2) + "px";
  const move = (x, y, k = 1) => "translate(" + x.toFixed(2) + "px," + y.toFixed(2) + "px)" + (k === 1 ? "" : " scale(" + k.toFixed(5) + ")");

  // An SF Symbol (exported as a mask), a Fluent (f) or a Material (m) icon, or a part of the brand.
  function sym(name, size, color, parent) {
    const url = "url(/assets/symbols/" + name + ".png)";
    return el("i.sym", { "data-symbol": name, style: { width: size, height: size, background: color || "currentColor", webkitMaskImage: url, maskImage: url } }, parent);
  }
  function icon(from, name, size, parent) {
    const svg = window.NC_ICONS[from][name];
    if (!svg) console.error("no icon", from, name);
    return el("i.ico" + (from === "f" ? ".mono" : ""), { style: { width: size, height: size } }, parent, svg || "");
  }

  const rnd = (seed) => { const x = Math.sin(seed * 12.9898 + 78.233) * 43758.5453; return x - Math.floor(x); };
  // Where a node stands in one of its ancestors, in the units of that one. Transforms do not count.
  function place(node, inside) {
    let x = 0, y = 0, n = node;
    while (n && n !== inside) { x += n.offsetLeft; y += n.offsetTop; n = n.offsetParent; }
    return { x, y, w: node.offsetWidth, h: node.offsetHeight, cx: x + node.offsetWidth / 2, cy: y + node.offsetHeight / 2 };
  }

  window.F = { clamp, lerp, prog, E, bezier, spring, keys, track, camera, path, el, set, show, say, mark, attr, px, move, sym, icon, rnd, place };
})();

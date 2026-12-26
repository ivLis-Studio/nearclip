// Finds words that are cut in a finished picture: letters that touch the outline of something that stands over a screenshot, or an edge of the picture. A letter is
// a short stroke in another color, with the same background on both sides. One alone can be a line of the design, two or more close together are a word.
//   image: raw pixels from sharp, covers: [x, y, w, h, r] in pixels, what stands over the screenshots, own: what the layout draws at the edges itself, unit: pixels per
//   unit of the layout
export function cuts({ data, info: { width: W, height: H, channels: C } }, covers, own, unit) {
  const far = (i, j) => Math.abs(data[i] - data[j]) + Math.abs(data[i + 1] - data[j + 1]) + Math.abs(data[i + 2] - data[j + 2]), most = Math.round(30 * unit), near = 110 * unit, found = [];
  const mine = ([x, y]) => own.some(([a, b, w, h]) => x > a - 4 && x < a + w + 4 && y > b - 4 && y < b + h + 4);
  // The blue ring around the chosen card is no letter.
  const ring = (i) => data[i + 2] > 200 && data[i] < 130 && data[i + 1] < 140;
  // Along a row of points: where the letters are.
  const strokes = (points) => {
    const n = points.length, at = points.map(([x, y]) => (y * W + x) * C), list = []; let back = 0;
    // Paper, and not a photo: four pixels in a row in the same color on both sides.
    const calm = (k, s) => [1, 2, 3].every((t) => k + s * t < 0 || k + s * t >= n || far(at[k], at[k + s * t]) < 24);
    for (let i = 1; i < n; i++) {
      if (far(at[i], at[back]) < 60) { back = i; continue; }
      let j = i + 1; while (j < n && j - i <= most && far(at[j], at[back]) > 36) j++;
      const short = j < n && j - i <= most;
      if (short && calm(back, -1) && calm(j, 1) && !ring(at[i]) && !mine(points[i])) list.push(i);
      back = short ? j : i; i = back;
    }
    return list;
  };
  const look = (what, points) => {
    // What lies outside of the picture divides the line.
    for (let from = 0; from < points.length; ) {
      while (from < points.length && !(points[from][0] >= 0 && points[from][0] < W && points[from][1] >= 0 && points[from][1] < H)) from++;
      let to = from; while (to < points.length && points[to][0] >= 0 && points[to][0] < W && points[to][1] >= 0 && points[to][1] < H) to++;
      const part = points.slice(from, to), s = strokes(part);
      for (let k = 1, last = -Infinity; k < s.length; k++) if (s[k] - s[k - 1] < near && s[k] - last > 4 * near) { last = s[k]; found.push(what + " at " + part[s[k - 1]].join()); }
      from = to + 1;
    }
  };
  const row = (n, get) => Array.from({ length: Math.max(0, Math.round(n)) }, (_, i) => get(i).map(Math.round));
  look("lower edge", row(W, (i) => [i, H - 2])); look("upper edge", row(W, (i) => [i, 1])); look("left edge", row(H, (i) => [1, i])); look("right edge", row(H, (i) => [W - 2, i]));
  // Once around everything that is larger, a little outside of its outline.
  for (const [x, y, w, h, r] of covers) for (const d of [3 * unit + 1.5, 3 * unit + 5]) {
    const q = r + d, arc = (cx, cy, from) => row((Math.PI / 2) * q, (i) => { const a = from + i / q; return [cx + Math.cos(a) * q, cy + Math.sin(a) * q]; });
    look("at the outline of something larger", [...row(w - 2 * r, (i) => [x + r + i, y - d]), ...arc(x + w - r, y + r, -Math.PI / 2), ...row(h - 2 * r, (i) => [x + w + d - 1, y + r + i]), ...arc(x + w - r, y + h - r, 0),
      ...row(w - 2 * r, (i) => [x + w - r - i, y + h + d - 1]), ...arc(x + r, y + h - r, Math.PI / 2), ...row(h - 2 * r, (i) => [x - d, y + h - r - i]), ...arc(x + r, y + r, Math.PI)]);
  }
  // The same place shows up at both distances.
  const place = (t) => t.match(/(\d+),(\d+)$/).slice(1).map(Number);
  return found.filter((t, i) => !found.slice(0, i).some((o) => o.split(" at ")[0] === t.split(" at ")[0] && Math.hypot(place(o)[0] - place(t)[0], place(o)[1] - place(t)[1]) < 2 * near));
}

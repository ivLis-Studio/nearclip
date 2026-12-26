// Puts pictures on one sheet, each with its label under it.
//   node tools/sheet.mjs out.png --cols 4 --width 480 [--labels "a|b|c"] [--bg "#ffffff"] [--gap 16] pictures…
import sharp from "sharp";
const args = process.argv.slice(2), out = args.shift(), opt = { cols: 4, width: 480, gap: 16, bg: "#d9d8d2" }, files = [];
while (args.length) { const a = args.shift(); if (a.startsWith("--")) opt[a.slice(2)] = args.shift(); else files.push(a); }
const cols = +opt.cols, w = +opt.width, gap = +opt.gap, labels = opt.labels ? opt.labels.split("|") : [], lh = labels.length ? Math.round(w * (+opt.lh || 0.085)) : 0;
const pics = await Promise.all(files.map((f) => sharp(f).resize({ width: w }).png().toBuffer({ resolveWithObject: true })));
const h = Math.max(...pics.map((p) => p.info.height)), rows = Math.ceil(files.length / cols), W = gap + cols * (w + gap), H = gap + rows * (h + lh + gap);
const esc = (s) => s.replace(/&/g, "&amp;").replace(/</g, "&lt;"), parts = [];
pics.forEach((p, i) => {
  const x = gap + (i % cols) * (w + gap), y = gap + Math.floor(i / cols) * (h + lh + gap);
  parts.push({ input: p.data, left: x, top: y });
  if (labels[i]) parts.push({ input: Buffer.from("<svg xmlns='http://www.w3.org/2000/svg' width='" + w + "' height='" + lh + "'><text x='2' y='" + lh * 0.7 + "' font-family='Pretendard' font-weight='600' font-size='" + lh * 0.56 + "' fill='#101114'>" + esc(labels[i]) + "</text></svg>"), left: x, top: y + h });
});
await sharp({ create: { width: W, height: H, channels: 3, background: opt.bg } }).composite(parts).png().toFile(out);
console.log(out, W + "×" + H);

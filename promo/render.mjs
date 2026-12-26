// Renders the stage of the film (film/index.html) to stills or video.
//   node render.mjs --stills 3.4,4.9 [--lang ko] [--aspect h|v] [--dpr 1] [--blur] [--dir /tmp/stills]
//   node render.mjs --video out/video-ko-h.mp4 [--lang ko] [--aspect h|v] [--dpr 2 --scale 1920:1080] [--fps 60] [--step 4] [--most 32] [--from 2 --to 5] [--workers 4]
//   node render.mjs --video out/video-ko-h.mp4 --again 13.5-17,28-39 …       draws only the pieces these seconds are in again and keeps the others (same --workers)
//   node render.mjs --events out/events-ko-h.json [--lang ko] [--aspect h|v]      the sounds, for audio/score.py
//   node render.mjs --eval "expression" [--lang ko] [--aspect h|v]                what the stage says about itself, for tuning
//   node render.mjs --fonts                 (lists the Windows / Android faces found on this Mac)
// --aspect v renders the 9:16 cut (1080×1920 CSS pixels × dpr) for Shorts, Reels and TikTok. --page shows another page instead.
import { chromium } from "playwright-core";
import sharp from "sharp";
import { spawn } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { FACES, serve } from "./tools/serve.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
const argv = process.argv.slice(2);
const opt = {};
for (let i = 0; i < argv.length; i++) if (argv[i].startsWith("--")) opt[argv[i].slice(2)] = argv[i + 1] && !argv[i + 1].startsWith("--") ? argv[++i] : true;
const lang = opt.lang || "ko";
const dpr = +(opt.dpr || 1);
const fps = +(opt.fps || 60);
const aspect = opt.aspect === "v" ? "v" : "h";
const W = aspect === "v" ? 1080 : 1920, H = aspect === "v" ? 1920 : 1080;

if (opt.fonts) { for (const [name, file] of Object.entries(FACES)) console.log(name.padEnd(12), file || "— (falls back)"); process.exit(0); }
const { origin, close } = await serve();


async function openPage(browser, url = opt.page || "/film/index.html", size = { width: W, height: H }) {
  const page = await browser.newPage({ viewport: size, deviceScaleFactor: dpr });
  page.on("pageerror", (e) => console.error("page error:", e.message));
  page.on("console", (m) => { if (m.type() === "error") console.error("console:", m.text()); });
  await page.addInitScript("window.LANG = " + JSON.stringify(lang) + "; window.ASPECT = " + JSON.stringify(aspect) + ";");
  await page.goto(origin + url);
  await page.evaluate(() => window.ready);
  const cdp = await page.context().newCDPSession(page);
  return { page, cdp };
}

async function frame({ page, cdp }, t) {
  await page.evaluate((t) => { window.renderAt(t); return new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r))); }, t);
  const { data } = await cdp.send("Page.captureScreenshot", { format: "png", optimizeForSpeed: true, clip: { x: 0, y: 0, width: W, height: H, scale: dpr } });
  return Buffer.from(data, "base64");
}

// Motion blur: average sub-frames across a 180° shutter centred on t. The stage says how fast it moves at every 1/60 s
// (window.MOTION_SPEED, in CSS pixels per second), and there are as many samples as it takes for steps of at most --step pixels, up to --most.
const baseSamples = +(opt.samples || 1);
let speed = null;
const step = +(opt.step || 3), most = +(opt.most || 16);
function samplesAt(t) {
  if (speed) return Math.max(baseSamples, Math.min(most, Math.ceil((speed[Math.min(speed.length - 1, Math.max(0, Math.round(t * 60)))] * dpr * 0.5) / fps / step)));
  return baseSamples;
}
async function blurredFrame(p, t) {
  const n = samplesAt(t);
  if (n <= 1) return frame(p, t);
  const shutter = 0.5 / fps;
  let acc = null, info = null;
  for (let k = 0; k < n; k++) {
    const png = await frame(p, t - shutter / 2 + (shutter * (k + 0.5)) / n);
    const { data, info: i } = await sharp(png).raw().toBuffer({ resolveWithObject: true });
    info = i;
    if (!acc) acc = new Uint16Array(data.length);
    for (let j = 0; j < data.length; j++) acc[j] += data[j];
  }
  const out = Buffer.allocUnsafe(acc.length);
  for (let j = 0; j < acc.length; j++) out[j] = (acc[j] + (n >> 1)) / n;
  return sharp(out, { raw: { width: info.width, height: info.height, channels: info.channels } }).png({ compressionLevel: 1 }).toBuffer();
}

const browser = await chromium.launch({ channel: "chrome", headless: true, timeout: 60000, args: ["--force-color-profile=srgb", "--disable-lcd-text", "--hide-scrollbars", "--font-render-hinting=none"] });

if (opt.events) {
  const { page } = await openPage(browser);
  const data = await page.evaluate(() => ({ duration: window.DURATION, music: window.MUSIC, events: window.AUDIO_EVENTS }));
  fs.writeFileSync(opt.events, JSON.stringify(data, null, 1));
  console.log(opt.events, data.events.length, "events");
}

// --eval "expression": what the stage says about itself, for tuning.
if (opt.eval) {
  const { page } = await openPage(browser);
  console.log(JSON.stringify(await page.evaluate(opt.eval)));
}

if (opt.stills) {
  const p = await openPage(browser);
  speed = await p.page.evaluate(() => window.MOTION_SPEED || null);
  const dir = path.resolve(here, opt.dir || "out/stills");
  fs.mkdirSync(dir, { recursive: true });
  for (const t of String(opt.stills).split(",").map(Number)) {
    const out = path.join(dir, lang + (aspect === "v" ? "-v" : "") + "-" + t.toFixed(2) + ".png");
    fs.writeFileSync(out, await (opt.blur ? blurredFrame(p, t) : frame(p, t)));
    console.log(out);
  }
}

const crf = opt.crf || (dpr > 1 ? "14" : "15");

// One chunk of frames [first, last) → an H.264 file, in its own process.
if (opt.chunk) {
  const from = +opt.from, first = +opt.first, last = +opt.last;
  const p = await openPage(browser);
  speed = await p.page.evaluate(() => window.MOTION_SPEED || null);
  const ff = spawn("ffmpeg", ["-v", "error", "-y", "-f", "image2pipe", "-framerate", String(fps), "-c:v", "png", "-i", "-",
    // The matrix has to be said in the filter, and so do the tags: this ffmpeg drops -color_primaries and -color_trc of filtered frames.
    "-vf", "scale=" + (opt.scale || "iw:ih") + ":flags=lanczos:out_color_matrix=bt709:out_range=tv,format=yuv420p,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv",
    "-c:v", "libx264", "-preset", "slow", "-crf", crf, "-pix_fmt", "yuv420p", "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709",
    "-threads", "2", "-x264-params", "keyint=" + fps * 2, opt.chunk], { stdio: ["pipe", "inherit", "inherit"] });
  for (let f = first; f < last; f++) {
    const buf = await blurredFrame(p, from + f / fps);
    if (!ff.stdin.write(buf)) await new Promise((r) => ff.stdin.once("drain", r));
    if ((f - first + 1) % 30 === 0) console.log("+30");
  }
  ff.stdin.end();
  await new Promise((r) => ff.on("close", r));
}

if (opt.video) {
  const from = +(opt.from || 0), to = +(opt.to || (await (await openPage(browser)).page.evaluate(() => window.DURATION)));
  let total = Math.round((to - from) * fps);
  const workers = Math.max(1, +(opt.workers || 6));
  const size = Math.ceil(total / (workers * 3));
  fs.mkdirSync(path.join(here, "out"), { recursive: true });
  const tmp = fs.mkdtempSync(path.join(here, "out/.chunks-"));
  const started = Date.now();
  let done = 0;
  const queue = [];
  for (let first = 0, i = 0; first < total; first += size, i++) queue.push({ first, last: Math.min(total, first + size), file: path.join(tmp, "c" + String(i).padStart(3, "0") + ".mp4") });
  const files = queue.map((q) => q.file);
  // Every piece begins with a key frame, so an existing film comes apart at exactly these frames.
  if (opt.again) {
    const again = String(opt.again).split(",").map((r) => r.split("-").map((s) => +s * fps)), run = (...a) => new Promise((ok, no) => spawn("ffmpeg", ["-v", "error", "-y", ...a], { stdio: "inherit" }).on("close", (c) => (c ? no(new Error("ffmpeg " + c)) : ok())));
    await run("-i", opt.video, "-c", "copy", "-f", "segment", "-segment_frames", queue.slice(1).map((q) => q.first).join(","), "-reset_timestamps", "1", path.join(tmp, "c%03d.mp4"));
    const keep = queue.filter((q) => !again.some(([a, z]) => a < q.last && z >= q.first));
    for (const q of keep) queue.splice(queue.indexOf(q), 1);
    console.log("drawing " + queue.length + " of " + files.length + " pieces again");
  }
  const pass = ["--lang", lang, "--aspect", aspect, "--dpr", String(dpr), "--fps", String(fps), "--samples", String(baseSamples), "--crf", crf, "--from", String(from), ...(opt.page ? ["--page", opt.page] : []), "--step", String(step), "--most", String(most), ...(opt.scale ? ["--scale", opt.scale] : [])];
  if (opt.again) total = queue.reduce((n, q) => n + q.last - q.first, 0);
  async function worker() {
    while (queue.length) {
      const q = queue.shift();
      for (let attempt = 1; ; attempt++) {
        let counted = 0;
        try {
          await new Promise((resolve, reject) => {
            const child = spawn(process.execPath, [fileURLToPath(import.meta.url), "--chunk", q.file, "--first", String(q.first), "--last", String(q.last), ...pass], { stdio: ["ignore", "pipe", "inherit"] });
            child.stdout.on("data", (d) => {
              const n = 30 * (String(d).match(/\+30/g) || []).length;
              counted += n;
              done += n;
              const el = (Date.now() - started) / 1000;
              process.stdout.write("frames ~" + done + "/" + total + "  " + (done / el).toFixed(1) + " fps  eta " + Math.round(((total - done) * el) / Math.max(1, done)) + "s\n");
            });
            child.on("close", (code) => (code === 0 ? resolve() : reject(new Error("chunk failed " + q.file))));
          });
          break;
        } catch (error) {
          done -= counted;
          if (attempt >= 3) throw error;
          console.error("retrying " + path.basename(q.file) + " (" + error.message + ")");
        }
      }
    }
  }
  await Promise.all(Array.from({ length: workers }, worker));
  const list = path.join(tmp, "list.txt");
  fs.writeFileSync(list, files.map((f) => "file '" + f + "'").join("\n"));
  await new Promise((r) => spawn("ffmpeg", ["-v", "error", "-y", "-f", "concat", "-safe", "0", "-i", list, "-c", "copy", "-movflags", "+faststart", opt.video], { stdio: "inherit" }).on("close", r));
  for (const f of [...files, list]) fs.rmSync(f, { force: true });
  fs.rmdirSync(tmp);
  console.log(opt.video, "in", Math.round((Date.now() - started) / 1000) + "s");
}

await browser.close();
close();


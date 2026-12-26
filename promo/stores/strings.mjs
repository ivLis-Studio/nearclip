// The words of the interface in every language, straight from the catalogs of the apps, so that nothing in the pictures is made up.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const root = path.join(path.dirname(fileURLToPath(import.meta.url)), "../..");
const apple = JSON.parse(fs.readFileSync(path.join(root, "apple/Shared/Localizable.xcstrings"), "utf8")).strings;
const RESW = { ko: "ko-KR", en: "en-US", ja: "ja-JP", "zh-Hans": "zh-Hans", "zh-Hant": "zh-Hant", es: "es-ES", de: "de-DE" };
const VALUES = { ko: "values-ko", en: "values", ja: "values-ja", "zh-Hans": "values-zh-rCN", "zh-Hant": "values-zh-rTW", es: "values-es", de: "values-de" };

// The files the words come from: when one of them changes, the stand-ins are drawn again.
export const CATALOGS = [path.join(root, "apple/Shared/Localizable.xcstrings"), ...Object.values(RESW).map((d) => path.join(root, "windows/src/Nearclip.App/Strings", d, "Resources.resw")), ...Object.values(VALUES).map((d) => path.join(root, "android/app/src/main/res", d, "strings.xml"))];

const plain = (s) => s.replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&amp;/g, "&");
function windows(lang) {
  const file = path.join(root, "windows/src/Nearclip.App/Strings", RESW[lang], "Resources.resw"), out = {};
  for (const m of fs.readFileSync(file, "utf8").matchAll(/<data name="([^"]+)"[^>]*>\s*<value>([\s\S]*?)<\/value>/g)) out[m[1]] = plain(m[2]);
  return out;
}
function android(lang) {
  const out = {}, text = fs.readFileSync(path.join(root, "android/app/src/main/res", VALUES[lang], "strings.xml"), "utf8"), clean = (s) => plain(s).replace(/\\(['"@?])/g, "$1").replace(/\\n/g, "\n");
  for (const m of text.matchAll(/<string name="([^"]+)"[^>]*>([\s\S]*?)<\/string>/g)) out[m[1]] = clean(m[2]);
  for (const m of text.matchAll(/<plurals name="([^"]+)">([\s\S]*?)<\/plurals>/g)) { const form = (q) => m[2].match(new RegExp('quantity="' + q + '">([\\s\\S]*?)</item>')), other = form("other"), one = form("one"); if (other) out[m[1]] = clean(other[1]); if (one) out[m[1] + "_one"] = clean(one[1]); }
  return out;
}
const say = (key, lang) => {
  if (lang === "en") return key;
  const v = apple[key] && apple[key].localizations && apple[key].localizations[lang];
  if (!v) throw new Error("no " + lang + " for \"" + key + "\" in Localizable.xcstrings");
  return v.stringUnit ? v.stringUnit.value : v.variations.plural.other.stringUnit.value;
};
// The button of the system for pasting, which is not in the catalog.
const PASTE = { ko: "붙여넣기", en: "Paste", ja: "ペースト", "zh-Hans": "粘贴", "zh-Hant": "貼上", es: "Pegar", de: "Einsetzen" };
const KEYS = {
  results: "Results", today: "Today", yesterday: "Yesterday", pinned: "Pinned", snippet: "New snippet", image: "Image", send: "Send what you copied", sendInfo: "Copy in any app, then tap Paste",
  takeBack: "Take back", thisIphone: "This iPhone", thisIpad: "This iPad", thisMac: "This Mac", add: "Add Device", done: "Done", devices: "Devices", mine: "My devices", sameNetwork: "Connected · Same network", linked: "Connected",
  gets: "What this device gets", showCode: "Show my code", scan: "Scan QR Code", scanInfo: "Point the camera at the code on your computer.", scanTitle: "Scan to add a phone", nearby: "Nearby",
  nearbyInfo: "Computers and phones on this network that aren't yours yet.", looking: "Looking for devices…", history: "Bring the whole history along", historyInfo: "Without it, this device only gets what you copy from now on.",
  queue: "Paste in order", next: "Next", back: "Step back", skip: "Skip", end: "End", copy: "Copy", name: "Your other devices see this name.", check: "Check connection", search: "Search (phone, yesterday…)", now: "Just now",
};

export function strings(lang) {
  const a = Object.fromEntries(Object.entries(KEYS).map(([k, key]) => [k, say(key, lang)]));
  a.filters = ["All", "Text", "Links", "Images", "Pinned"].map((k) => say(k, lang));
  a.connected = say("Connected to %lld devices", lang).replace("%lld", "3");
  a.sent = say("Sent to %@ devices", lang).replace("%@", "3");
  a.newCode = say("New code in %@", lang).replace("%@", "29:58");
  a.paste = PASTE[lang];
  return { apple: a, windows: windows(lang), android: android(lang) };
}

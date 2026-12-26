// Which pictures there are: for every store its size, its series and the screenshots they need. "for" in promo/screens.json says the same from the other side.
// A series: [picture, field, the screenshot, what "there" is]. The fields are the three floors of the film. "file" names what is not part of a series.
export const LANGUAGES = ["ko", "en", "ja", "zh-Hans", "zh-Hant", "es", "de"];

const iphone = [["here", "iris", "iphone/history", "mac"], ["photo", "paper", "mac/bar"], ["search", "ink", "iphone/search"], ["folders", "iris", "iphone/folders"], ["oops", "paper", "iphone/sent"], ["qr", "ink", "iphone/add"], ["secret", "iris", "iphone/devices"]];
const tablet = [["here", "iris", "android-tablet/history", "pc"], ["search", "paper", "android-tablet/search"], ["folders", "ink", "android-tablet/folders"], ["qr", "iris", "android-tablet/add"]];

export const STORES = {
  "app-store/iphone-69": { size: [1320, 2868], layout: "tall", device: "iphone", series: iphone },
  "app-store/iphone-63": { size: [1206, 2622], layout: "tall", device: "iphone", series: iphone },
  "app-store/ipad-13": { size: [2064, 2752], layout: "tall", device: "ipad", series: [["here", "iris", "ipad/history", "mac"], ["photo", "paper", "mac/bar"], ["search", "ink", "ipad/search"], ["folders", "iris", "ipad/folders"], ["qr", "paper", "ipad/add"]] },
  "app-store/mac": { size: [2880, 1800], layout: "wide", device: "mac", series: [["here", "iris", "mac/history", "iphone"], ["photo", "paper", "mac/bar"], ["table", "ink", "mac/queue"], ["search", "iris", "mac/search"], ["folders", "paper", "mac/folders"], ["qr", "ink", "mac/add"], ["secret", "iris", "mac/devices"]] },
  "google-play/phone": { size: [1440, 2560], layout: "tall", device: "android", series: [["here", "iris", "android/history", "pc"], ["photo", "paper", "windows/bar"], ["code", "ink", "windows/code"], ["search", "iris", "android/search"], ["folders", "paper", "android/folders"], ["oops", "ink", "android/sent"], ["qr", "iris", "android/add"], ["secret", "paper", "android/devices"]] },
  "google-play/tablet-7": { size: [1920, 1080], layout: "tablet", device: "android-tablet", series: tablet },
  "google-play/tablet-10": { size: [2560, 1440], layout: "tablet", device: "android-tablet", series: tablet },
  "google-play/feature": { size: [1024, 500], layout: "feature", device: "android", series: [["feature", "iris", "android/history"]] },
  "store/screenshots": { size: [3840, 2160], layout: "wide", device: "windows", series: [["here", "iris", "windows/history", "macPaste"], ["code", "ink", "windows/code"], ["photo", "paper", "windows/bar"], ["search", "iris", "windows/search"], ["table", "ink", "windows/queue"], ["folders", "paper", "windows/folders"], ["qr", "iris", "windows/add"], ["secret", "ink", "windows/devices"]] },
  "store/trailer": { size: [1920, 1080], layout: "art", langs: ["ko", "en"], series: [["thumbnail", "iris"]], file: (lang) => "store/trailer/Nearclip-trailer-" + lang + "-thumbnail.png" },
  "store/art/box": { size: [2160, 2160], layout: "art", langs: ["en"], series: [["box", "iris"]], file: () => "store/art/BoxArt-2160x2160.png", half: "store/art/BoxArt-1080x1080.png" },
  "store/art/poster": { size: [1440, 2160], layout: "art", langs: ["en"], series: [["poster", "iris"]], file: () => "store/art/PosterArt-1440x2160.png", half: "store/art/PosterArt-720x1080.png" },
  "store/art/hero": { size: [3840, 2160], layout: "art", langs: ["en"], series: [["hero", "iris"]], file: () => "store/art/SuperHeroArt-3840x2160.png", half: "store/art/SuperHeroArt-1920x1080.png" },
  // The banner has round corners and nothing behind them, for the light and the dark page of GitHub.
  "github/banner": { size: [3200, 1200], layout: "banner", langs: ["ko", "en"], round: 80, more: ["windows/bar"], series: [["banner", "paper", "android/history"], ["banner", "ink", "android/history"]], file: (lang, n) => "github/banner-" + lang + "-" + ["light", "dark"][n] + ".png" },
  "github/social": { size: [1280, 640], layout: "banner", langs: ["ko", "en"], more: ["windows/bar"], series: [["social", "iris", "android/history"]], file: (lang) => "github/social-preview-" + lang + ".png" },
  // The website: what a link to it shows, and the app on each system, twice as large as the page has them and with nothing behind them.
  "website/og": { size: [1200, 630], layout: "banner", langs: ["ko", "en"], more: ["windows/bar"], series: [["social", "iris", "android/history"]], file: (lang) => "website/og-" + lang + ".png" },
  "website/app-mac": { size: [1350, 1880], layout: "site", langs: ["ko", "en"], clear: true, series: [["mac", "none", "mac/history"]], file: (lang) => "website/app-mac-" + lang + ".png" },
  "website/app-win": { size: [1288, 1880], layout: "site", langs: ["ko", "en"], clear: true, series: [["win", "none", "windows/history"]], file: (lang) => "website/app-win-" + lang + ".png" },
  "website/app-android": { size: [894, 1880], layout: "site", device: "android", langs: ["ko", "en"], clear: true, series: [["phone", "none", "android/history"]], file: (lang) => "website/app-android-" + lang + ".png" },
  "website/app-ios": { size: [918, 1880], layout: "site", device: "iphone", langs: ["ko", "en"], clear: true, series: [["phone", "none", "iphone/history"]], file: (lang) => "website/app-ios-" + lang + ".png" },
};

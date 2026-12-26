// What the search of the app finds, for the cards of the film: a short version of spec/search.py and spec/meaning.py. The words that mean a
// kind or a day are only the ones the film needs.
(function () {
  const LEADS = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ", VOWELS = "ㅏㅐㅑㅒㅓㅔㅕㅖㅗㅘㅙㅚㅛㅜㅝㅞㅟㅠㅡㅢㅣ", TAILS = " ㄱㄲㄳㄴㄵㄶㄷㄹㄺㄻㄼㄽㄾㄿㅀㅁㅂㅄㅅㅆㅇㅈㅊㅋㅌㅍㅎ";
  const PAIRS = { "ㄳ": "ㄱㅅ", "ㄵ": "ㄴㅈ", "ㄶ": "ㄴㅎ", "ㄺ": "ㄹㄱ", "ㄻ": "ㄹㅁ", "ㄼ": "ㄹㅂ", "ㄽ": "ㄹㅅ", "ㄾ": "ㄹㅌ", "ㄿ": "ㄹㅍ", "ㅀ": "ㄹㅎ", "ㅄ": "ㅂㅅ" }, GROWING = { "ㅗ": "ㅘㅙㅚ", "ㅜ": "ㅝㅞㅟ", "ㅡ": "ㅢ" };
  const fold = (s) => s.normalize("NFC").toLowerCase();
  const parts = (c) => { const n = c.charCodeAt(0) - 0xac00; return n >= 0 && n < 11172 ? [LEADS[Math.floor(n / 588)], VOWELS[Math.floor((n % 588) / 28)], TAILS[n % 28]] : null; };
  const begins = (c, t, i) => { if (i >= t.length) return false; const s = parts(t[i]); return t[i] === c || (s && s[0] === c); };
  function grown(c, t, i) {
    const want = parts(c), have = i < t.length ? parts(t[i]) : null;
    if (!want || !have || want[0] !== have[0]) return -1;
    if (want[2] === " ") return have[1] === want[1] || (GROWING[want[1]] || "").includes(have[1]) ? i + 1 : -1;
    if (have[1] !== want[1]) return -1;
    if (have[2] === want[2] || (PAIRS[have[2]] || " ")[0] === want[2]) return i + 1;
    const [stays, goes] = PAIRS[want[2]] ? [PAIRS[want[2]][0], PAIRS[want[2]][1]] : [" ", want[2]], after = i + 1 < t.length ? parts(t[i + 1]) : null;
    return have[2] === stays && after && after[0] === goes ? i + 2 : -1;
  }
  function end(w, t, i) {
    for (let k = 0; k < w.length; k++) {
      const c = w[k];
      if (i < t.length && t[i] === c) i++;
      else if (PAIRS[c]) { if (!(begins(PAIRS[c][0], t, i) && begins(PAIRS[c][1], t, i + 1))) return -1; i += 2; }
      else if (LEADS.includes(c) && begins(c, t, i)) i++;
      else return k === w.length - 1 ? grown(c, t, i) : -1;
    }
    return i;
  }
  const inText = (word, text) => { const w = fold(word), t = fold(text); for (let i = 0; i < t.length; i++) if (end(w, t, i) >= 0) return true; return false; };
  const KIND = { "전화": "phone", "전화번호": "phone", "연락처": "phone", phone: "phone", "링크": "link", link: "link", "색상": "color", color: "color" }, DAY = { "오늘": 0, today: 0, "어제": 1, yesterday: 1, "그저께": 2 };

  // How well a card fits, null when it does not. a: [device, app, time, days ago, kind, content, more]
  function rank(query, a, names) {
    const [dev, app, , days, kind, content, more = {}] = a, wanted = query.split(" ").filter(Boolean), keywords = more.keywords || [];
    if (!wanted.length) return 0;
    const fields = [content, names[dev], app, more.host || ""], kinds = [kind === "photo" ? "image" : kind, /01[016-9]-?\d{3,4}-?\d{4}|\(\d{3}\) \d{3}-\d{4}/.test(content) ? "phone" : ""];
    const whole = fold(wanted.join(" "));
    if (keywords.some((k) => fold(k) === whole)) return 0;
    if (keywords.some((k) => end(whole, fold(k), 0) >= 0)) return 1;
    const literal = (w) => keywords.some((k) => inText(w, k)) || fields.some((f) => inText(w, f));
    if (wanted.every(literal)) return 2;
    const means = (w) => KIND[fold(w)] && kinds.includes(KIND[fold(w)]) || DAY[fold(w)] === days;
    return wanted.every((w) => means(w) || literal(w)) ? 3 : null;
  }
  // The places of the cards that fit, best first.
  window.findCards = (query, list, names) => list.map((a, i) => [rank(query, a, names), i]).filter(([r]) => r != null).sort((x, y) => x[0] - y[0] || x[1] - y[1]).map(([, i]) => i);
})();

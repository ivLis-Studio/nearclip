// Where everything stands on the floor, once for 16:9 and once for 9:16. Units are pixels of the full HD picture at zoom 1.
// Devices are frames through which the floor shines: { x, y, s: units per point, w, h: size of the screen in points }.
// Zones are lists of rectangles, everything else is paper. Words: [x, y, size], with "on" in the points of that screen.
// The ways of the clip come from what is measured: M.text the selected line, M.input the field of the chat, M.digits the code in the message,
// M.toast the notice for it, M.first the place of the newest card on the Mac, M.oops the notice on the slide.
(function () {
  const EN = window.LANG === "en", FAR = 30000;
  const h = {
    W: 1920, H: 1080,
    zones: { iris: [[6100, -9000, FAR, 13050]], ink: [[-9000, 4050, FAR + 9000, 9000]] },
    zoneNames: { home: [28, EN ? 3780 : 3690, 200], office: [6290, 3690, 200], out: [28, 6010, 200] },
    dev: {
      mac: { x: 0, y: 0, s: 2.8, w: 1024, h: 640 },
      pc: { x: 7400, y: 0, s: 2.8, w: 1100, h: 620 },
      ipad: { x: 880, y: 2250, s: 1.75, w: 1194, h: 834 },
      phone: { x: 9500, y: 1912, s: 2.5, w: 412, h: 915 },
      iphone: { x: 4100, y: 4150, s: 2.5, w: 402, h: 874 },
    },
    // Inside the screens, in points.
    note: { x: 330, y: 144, w: 640, h: 440 },
    chat: { x: 20, y: 40, w: 304, h: 288 },
    browser: { x: 352, y: 24, w: 640, h: 540 },
    verify: { x: 30, y: 300 }, form: { x: 34, y: 4, w: 262, step: 68 },
    queue: [24, 172], strip: [283, 226, 1], menu: { x: 60, y: 274, w: 330 },
    // The notice for a code (UI.CODE is its size), at the corner of the screen above the taskbar.
    toastAt: [1100 - 12 - 330, 564 - 175],
    add: { x: 392, y: 60, w: 620, h: 470, q: 236, col: 320 },
    signs: {
      copy: [3070, 176, 236], paste: [6500, 200, 206], code: [8463, 1848, 200], table: { on: "pc", at: [24, 26, 66] },
      photo: [2960, 5570, 206], history: { on: "mac", at: [26, 74, 98] }, count: { on: "mac", at: [998, 74 + 98 * 1.04, 98], right: true }, folders: [40, 2560, 212], oops: [5290, 5570, 206],
      map: EN ? [3360, 1210, 530] : [3360, 1150, 690], mapSub: EN ? [3380, 2960, 232] : [3380, 3470, 232], qr: { on: "mac", at: [34, 150, 78] },
    },
    typed: { x: 26, bottom: 362, w: 980, size: EN ? 116 : 136 },
    // The first key of each group, and for the form how far the next one is and how large they are.
    keys: { note: [1905, 1075], chat: [6505, 915], form: [9270, 520], step: 194, k: 0.92 },
    ways: (M) => ({
      copy: [M.text, [M.input[0], M.text[1]]],
      code: [M.digits, [M.digits[0], M.toast[1]]],
      photo: [[7893, 880], [7893, 5400], [4602, 5400]],
      toMac: [[4602, 5400], [3130, 5400], [3130, M.first[1]], M.first],
      toPad: [[1470, 1500], [1470, 2900]],
      oops: [[1470, 3300], [1470, 5400], [4602, 5400]],
      toPhone: [[4602, 5400], [10015, 5400], [10015, 4000]],
      slip: [[4602, 5400], [7893, 5400], [7893, M.oops[1]], M.oops],
    }),
    // How large the notice on the slide jumps out, in units per point, and how large the photo is.
    wide: 5.74, photoK: 1, oopsAt: null,
    cam: {
      note: { x: 1820, y: 883, z: 0.98 }, out: { x: 2500, y: 850, z: 0.59 }, chat: { x: 7387, y: 612, z: 0.97 }, code: { x: 9509, y: 1697, z: 0.815, vz: 0.006 }, form: { x: 8440, y: 618, z: 0.878, vz: 0.004 },
      iphone: { x: 4046, y: 5430, z: 0.76 }, bar: { x: 1433, y: 936, z: 0.632, vz: 0.003 }, found: { x: 1250, y: 1015, z: 0.7, vz: 0.004 }, pad: { x: 1006, y: 2778, z: 0.88, vz: 0.006 }, tap: { x: 5195, y: 5430, z: 0.76 },
      slide: { x: 8940, y: 868, z: 0.588 }, map: { x: 5190, y: 3151, z: 0.152 }, qr: { x: 986, y: 800, z: 0.925, vz: 0.004 }, joined: EN ? { x: 2040, y: 692, z: 0.945, vz: 0.004 } : { x: 1960, y: 690, z: 0.925, vz: 0.004 },
      way: 0.6,
    },
    newPhone: { s: 2.0, w: 412, h: 915, eye: 400, head: 150, foot: 655 }, aside: [895, 290],
    end: { tile: [140, 92, 236], name: [112, 364, 474], line: [0, 74, 0], fit: ["c", "p"], first: [140, 896, 44], small: [140, 965, 30], url: [0, 896, 44] },
  };

  const v = {
    W: 1080, H: 1920,
    zones: { iris: [[1470, 2400, FAR, 3750], [3130, 6100, FAR, 9000]], ink: [[-9000, 5700, 10600, 9000], [1400, 6150, 1730, 9000]] },
    zoneNames: { home: [2790, 560, 200], office: [2700, 2520, 190], out: [1740, 6270, 200] },
    dev: {
      mac: { x: 0, y: 0, s: 2.6, w: 1024, h: 640 },
      pc: { x: 1570, y: 2950, s: 2.6, w: 1100, h: 620 },
      ipad: { x: -60, y: 3010, s: 1.75, w: 834, h: 1194 },
      phone: { x: 3390, y: 5120, s: 2.4, w: 412, h: 915 },
      iphone: { x: 700, y: 6320, s: 2.3, w: 402, h: 874 },
    },
    note: EN ? { x: 532, y: 150, w: 412, h: 440, inset: 31 } : { x: 540, y: 150, w: 390, h: 440 },
    chat: { x: 20, y: 24, w: 340, h: 222 },
    browser: { x: 392, y: 24, w: 690, h: 540 },
    verify: { x: 306, y: 160 }, form: { x: 34, y: 170, w: 195, step: 68, cols: 2 },
    queue: [412, 24], strip: [622, 240, 0.82], menu: { x: 418, y: 280, w: 330 },
    toastAt: [1100 - 12 - 330, 564 - 175],
    add: { x: 24, y: 206, w: 640, h: 416, q: 220, col: 370 },
    signs: {
      copy: [1650, 1758, EN ? 196 : 214], paste: [1640, 2468, EN ? 200 : 206], code: [3400, 4668, EN ? 146 : 190], table: [2700, 2468, 190],
      photo: [678, 5812, EN ? 164 : 176], history: { on: "mac", at: [26, 40, EN ? 70 : 78] }, count: { on: "mac", at: [26, EN ? 40 + 2 * 70 * 1.02 : 40 + 2 * 78 * 1.04, EN ? 70 : 78] }, folders: [-60, 2556, 196], oops: [712, 8405, 184],
      map: [1650, 4640, EN ? 292 : 330], mapSub: EN ? [1658, 5560, 172] : [1658, 5722, 172], qr: { on: "mac", at: [26, 32, 72] },
    },
    typed: { x: 26, bottom: 360, w: 392, size: EN ? 78 : 98 },
    keys: { note: [1900, 1240], chat: [1640, 3630], form: [3560, 3000], step: 162, k: 0.8 },
    ways: (M) => ({
      copy: [M.text, [2520, M.text[1]], [2520, M.input[1]], M.input],
      code: [M.digits, [4190, M.digits[1]], [4190, M.toast[1]], M.toast],
      photo: [[3040, 3300], [3230, 3300], [3230, 6900], [1162, 6900]],
      toMac: [[1162, 6900], [-270, 6900], [-270, M.first[1]], M.first],
      toPad: [[720, 1400], [720, 3700]],
      oops: [[430, 4700], [430, 7330], [1162, 7330]],
      toPhone: [[1162, 6900], [3880, 6900]],
      slip: [[1162, 6900], [3230, 6900], [3230, M.oops[1]], M.oops],
    }),
    wide: 7.9, photoK: 0.86, oopsAt: [3000, 4362],
    cam: {
      note: EN ? { x: 1918, y: 1272, z: 0.93 } : { x: 1911, y: 1236, z: 0.97 }, out: { x: 1911, y: 1330, z: 0.56 }, chat: { x: 2070, y: 3264, z: 1.06 }, code: { x: 3896, y: 5026, z: 0.94 }, code2: { x: 3892, y: 4500, z: 0.94 }, form: { x: 3190, y: 3395, z: 0.8 },
      iphone: { x: 1162, y: 6540, z: 0.97 }, iphone2: { x: 1162, y: 7850, z: 0.98 }, bar: { x: 505, y: 800, z: 0.985, vz: 0.003 }, found: { x: 512, y: 840, z: 1.02, vz: 0.004 }, pad: { x: 420, y: 3283, z: 0.96, vz: 0.006 }, tap: { x: 1162, y: 8138, z: 0.835 },
      slide: { x: 3000, y: 3900, z: 0.355 }, map: { x: 2065, y: 4370, z: 0.2 }, qr: { x: 515, y: 850, z: 0.97, vz: 0.004 }, ask: { x: 515, y: 1496, z: 0.97, vz: 0.004 }, joined: { x: 515, y: 1490, z: 0.97, vz: 0.004 },
      way: 0.56,
    },
    newPhone: { s: 1.9, w: 412, h: 915, eye: 258, head: 92, foot: 470 }, aside: [0, 830],
    end: { tile: [88, 236, 250], name: [70, 534, 262], line: [84, 858, 116], first: [90, 1158, 50], small: [90, 1306, 35], url: [90, 1428, 50] },
  };
  window.LAYOUT = { h, v };
})();

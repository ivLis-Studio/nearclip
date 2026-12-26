# The launch film and the pictures of the stores

Both are made from code, in Korean and English, the pictures in seven languages: the screens, the motion, the score and every sound. They share one look. Three flat colours (paper `#F2F1EC`,
ink `#101114`, Iris `#4C5BF5`), large words, and a clip that travels closed along a track from one device to the next.

```bash
promo/make.sh                         # the film: Korean and English, 16:9 and 9:16
promo/make.sh ko                      # one language
PROMO_ASPECTS=v promo/make.sh en      # one cut
PROMO_PARTS="sound cuts" promo/make.sh   # without drawing the pictures again

promo/stores.sh                       # all pictures of all stores
promo/stores.sh --only app-store/mac --langs ko,en
```

Everything lands in `promo/out/`.

## The film

49.8 seconds at 60 fps, in one take. Outputs per language:

| File | What it is for |
| --- | --- |
| `Nearclip-promo-<lang>-master.mp4`, `-vertical-master.mp4` | 1920×1080 and 1080×1920, for YouTube, Shorts, Reels and TikTok |
| `Nearclip-promo-<lang>-1080p.mp4`, `-vertical.mp4` | the same below 10 MB, for the website and as a GitHub attachment |
| `Nearclip-promo-<lang>-poster.png`, `-vertical-poster.png` | the end card |
| `store/trailer/Nearclip-trailer-<lang>.mp4` | encoded as Partner Center recommends. The first picture of it comes from `stores.sh` |

One Tuesday afternoon of somebody who has to organise the outing of the team. A line of a note is selected, the selection runs out of the window and becomes the track. On its way
the clip is closed and shows three bars, because nobody can read it there. On a device it opens. The three bars are the ones of the app icon, so the film ends in the icon.

| Seconds | What happens |
| --- | --- |
| 0 to 4.9 | A line copied on the Mac is pasted into a chat on the PC |
| 5.4 to 8.6 | A verification code from the phone is typed into the browser with one click |
| 8.6 to 13.2 | A row of a table is split into cells and pasted into a form |
| 13.2 to 15.6 | A photo from the iPhone |
| 15.6 to 24.6 | The history along the bottom of the screen: "어제 전화번호", then first consonants, "ㄱㅈ" for 계좌 |
| 24.6 to 27.9 | Folders that fill themselves |
| 27.9 to 34.2 | Something sent by mistake is taken back from every device |
| 34.2 to 38.8 | The whole floor: three networks, and nobody in the middle |
| 38.8 to 43.9 | One code, from nothing to the whole history |
| 43.9 to 49.8 | The icon |

How it works:

- `film/` is the stage. `renderAt(t)` draws the moment t and nothing else, so every frame can be drawn alone and in any order. `layout.js` says where things stand on the floor, once for 16:9 and
  once for 9:16. `film.js` has the times (`T`, in beats of 0.6 s), `take.js` the camera and everything that moves, `copy.js` every word, `screens.js` the screens of the apps, and `find.js` the search:
  what the film finds is what `spec/meaning.py` finds.
- `render.mjs` draws the frames with headless Chrome, twice as large, and averages as many moments per frame as the speed of the picture needs. After a small change `--again 13.5-17,28-39` draws only
  the pieces these seconds are in and keeps the others. `--stills` makes single pictures.
- `cues.js` lists what can be heard, taken from what can be seen, and `audio/score.py` turns that into the score and the sounds, without samples: 100 BPM, −14.2 LUFS, with a true peak of −1.7 dBTP that the encoder raises to about −1.2 in the masters.
- While the camera rests, nothing that is to be read is closer to an edge than 4 % of the width and 5 % of the height. The large words of the vertical cut stay out of its lower 20 %. Only screens of devices run into it.

## The pictures of the stores

`screens.json` lists the real screenshots they need: which screen of which device, in what state, with which data, in seven languages. `tools/acceptance/store_screens.py` prepares
the devices with their history, a script per platform takes the pictures (`apple/tools/store_screens_ios.py` and `store_screens_mac.py`, `tools/acceptance/store_screens_windows.py` and `store_screens_android.py`), and they go into `out/screens/<device>/<lang>/<state>.png`. `tools/check-screens.py` holds the data against `spec/` and says what is missing.

`stores.sh` makes the pictures from them. A screenshot that is not there is drawn from the same data and the strings of the apps, and the script says so at the end. So it can run at any time.
`--screens <an empty folder> --out <another folder>` draws everything with these stand-ins, to compare them with the real screens.

- `stores/pictures.mjs` has the series of every store: which claims in which order, on which colour, with which screenshot. A new store or size is a line there.
- `stores/copy.mjs` has the claims and the lines under them, written for each language with the line breaks set by hand.
- `stores/layouts.js` says where things stand, `stores/stage.js` draws them. What is shown larger than in the screenshot is drawn over the place where it is, with the same words. `build.mjs` finds these
  places in the screenshots: the first row, the search field, the code to scan with its white plate, the button on the notice for a verification code. Words that would be cut at the edge of
  something larger are painted over, and so is the address of the computer under the code. The menu bar and the taskbar in the pictures for the website are drawn.
- A screen of Android ends between two rows of its list. On the iPhone, the iPad and the Mac the row goes away that the edge of the picture or something enlarged would cut. What the edge of the screen itself cuts is painted over: the last filter in languages with long words, half a line at the end, and
  under the code its clock and the address. So are two oddities of the emulator in the status bar, a second sign for the network and an exclamation mark in the one for the mobile network. The banners show the history of the PC next to the phone, scrolled by one card, so that both say the same about every item.
- Every picture is checked for its size, an alpha channel, and text that is cut, runs over or comes too near to the edge. A row of an Android list that is cut by the picture is a finding, too.
- In the finished pictures `stores/cuts.mjs` looks for letters that touch the outline of something enlarged or an edge of the picture. It prints where, as a hint, and does not stop the script.

The App Store never shows or names other systems (guideline 2.3.10), and the pictures of the Mac show nothing the App Store edition cannot do: it does not paste by itself and types no codes.

Contact sheets are in `out/sheets/`, the captions for the Microsoft Store in `out/store/captions.json`, and what `website/tools/media.sh` needs in `out/website/`.

## Requirements and assets

macOS with Google Chrome, Node, Python 3, ffmpeg and ImageMagick. The scripts install the Node packages and a Python environment (numpy, scipy, pyloudnorm) when they are missing, export the SF Symbols from
this Mac (`tools/export-symbols.swift`, Apple's symbols may not be passed on) and collect the other icons (`tools/make-icons.mjs`: the Material Symbols of the Android app, Fluent UI System Icons, the brand, and
a QR code that opens the website). Segoe UI, Malgun Gothic and Roboto may not be passed on either: `tools/serve.mjs` reads them from the Microsoft Office of this Mac, and without it system fonts take their place.
The words are set in Pretendard and Pretendard JP, which have to be installed, and Noto Sans for Chinese. The photo of Lisbon was made for the film of Pickverter, the other pictures are drawn.

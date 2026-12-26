#!/bin/bash
# Builds the launch film of Nearclip: the sound and the picture of every cut, the smaller editions, the posters and the trailers for the Microsoft Store.
#   promo/make.sh [ko|en|all]          (default: all)
#   PROMO_ASPECTS="h v"                16:9 and 9:16 (default both)
#   PROMO_PARTS="picture sound cuts"   only some of the steps (default all; the picture takes about 20 minutes per cut)
#   PROMO_WORKERS=4                    Chrome renderers at the same time
# Outputs per language in out/:
#   Nearclip-promo-<lang>-master.mp4 (1920×1080) and -vertical-master.mp4 (1080×1920)   as good as it gets, for YouTube, Shorts, Reels, TikTok
#   Nearclip-promo-<lang>-1080p.mp4 and -vertical.mp4                                    the same below 10 MB, for the website and GitHub
#   Nearclip-promo-<lang>-poster.png and -vertical-poster.png                            the end card
#   store/trailer/Nearclip-trailer-<lang>.mp4                                            for Partner Center (its thumbnail comes from stores.sh)
#   website/pair-<1|2|3>-<lang>.png                                                      three moments for the page, 2400×1350
#   sheets/film-<lang>-<h|v>.png                                                         two frames of every second, five seconds in a row (ten in the vertical one)
set -euo pipefail
cd "$(dirname "$0")"

LANGS="${1:-all}"
[ "$LANGS" = "all" ] && LANGS="ko en"
ASPECTS="${PROMO_ASPECTS:-h v}"
PARTS="${PROMO_PARTS:-picture sound cuts}"
WORKERS="${PROMO_WORKERS:-4}"
has() { case " $PARTS " in *" $1 "*) return 0 ;; *) return 1 ;; esac; }

[ -d node_modules ] || npm install --silent
[ -x .venv/bin/python ] || { python3 -m venv .venv && .venv/bin/pip install -q numpy scipy pyloudnorm; }
[ -d assets/symbols ] || swift tools/export-symbols.swift assets/symbols
[ film/icons.js -nt tools/make-icons.mjs ] || node tools/make-icons.mjs
mkdir -p out/store/trailer out/website out/sheets
log=$(mktemp -d)
BT709=(-color_primaries bt709 -color_trc bt709 -colorspace bt709)

for L in $LANGS; do
  for A in $ASPECTS; do
    if [ "$A" = v ]; then SIZE=1080:1920; MASTER=vertical-master; SMALL=vertical; POSTER=vertical-poster; STILL="$L-v"; RATE=224k; else SIZE=1920:1080; MASTER=master; SMALL=1080p; POSTER=poster; STILL="$L"; RATE=160k; fi
    pic="out/video-$L-$A.mp4"; wav="out/audio-$L-$A.wav"; base="out/Nearclip-promo-$L"

    if has sound; then
      echo "▸ $L $A: sound"
      node render.mjs --lang "$L" --aspect "$A" --events "out/events-$L-$A.json"
      .venv/bin/python audio/score.py "out/events-$L-$A.json" "$wav"
    fi
    if has picture; then
      echo "▸ $L $A: picture"
      # Twice as large and then scaled down: clean edges. Steps of 2 pixels in the motion blur, and at most 32 of them.
      node render.mjs --lang "$L" --aspect "$A" --video "$pic" --dpr 2 --scale "$SIZE" --step 4 --most 32 --crf 12 --workers "$WORKERS"
    fi
    if has cuts; then
      echo "▸ $L $A: cuts"
      # The score has a true peak of -1.7 dBTP. At 256 kbps the encoder raises it to -0.2, at 384 only to about -1.2.
      ffmpeg -v error -y -i "$pic" -i "$wav" -map 0:v -map 1:a -c:v copy -c:a aac -b:a 384k -ar 48000 -shortest -movflags +faststart "$base-$MASTER.mp4"
      # GitHub takes videos up to 10 MB: two passes at a rate that ends below that. RATE is the one at which the encoder raises the peak of the sound least.
      V=(-c:v libx264 -preset veryslow -tune animation -profile:v high -pix_fmt yuv420p -b:v 1350k -maxrate 6M -bufsize 12M -g 120 "${BT709[@]}" -passlogfile "$log/$L-$A")
      ffmpeg -v error -y -i "$pic" "${V[@]}" -pass 1 -an -f null /dev/null
      ffmpeg -v error -y -i "$pic" -i "$wav" -map 0:v -map 1:a "${V[@]}" -pass 2 -c:a aac -b:a "$RATE" -ar 48000 -shortest -movflags +faststart "$base-$SMALL.mp4"
      [ "$(stat -f %z "$base-$SMALL.mp4")" -lt 10000000 ] || { echo "$base-$SMALL.mp4 has more than 10 MB"; exit 1; }
      node render.mjs --lang "$L" --aspect "$A" --stills 49.5 --dpr 2 --dir "$log" > /dev/null
      magick "$log/$STILL-49.50.png" -filter Lanczos -resize "${SIZE/:/x}!" -alpha off -define png:color-type=2 "$base-$POSTER.png"
      if [ "$A" = v ]; then W=170; COLS=20; else W=300; COLS=10; fi
      ffmpeg -v error -y -i "$pic" -vf "fps=2,scale=$W:-2:flags=lanczos,tile=${COLS}x$((100 / COLS)):padding=6:margin=6:color=white" -frames:v 1 -update 1 "out/sheets/film-$L-$A.png"
      ls -l "$base-$MASTER.mp4" "$base-$SMALL.mp4" "$base-$POSTER.png" | awk '{ printf "✓ %s  %.1f MB\n", $NF, $5 / 1e6 }'

      if [ "$A" = h ]; then
        # The line in the chat, the code in the browser, and what should not have been sent.
        node render.mjs --lang "$L" --stills 4.35,8.3,31.3 --dpr 2 --dir "$log" > /dev/null
        i=1; for t in 4.35 8.30 31.30; do magick "$log/$L-$t.png" -filter Lanczos -resize 2400x1350 -alpha off "out/website/pair-$i-$L.png"; i=$((i + 1)); done
        # Microsoft's recommendations for trailers: H.264 High, progressive 4:2:0, two consecutive B-frames, a closed GOP of half the frame rate
        # (60 fps → 30 frames), CABAC, at most 50 Mbps (two passes at 14); AAC-LC, 48 kHz stereo, 384 kbps; no metadata, no edit lists, the index
        # up front.
        V=(-vf "setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv" -c:v libx264 -preset slow -profile:v high -level:v 4.2 -pix_fmt yuv420p
          -b:v 14M -maxrate 16M -bufsize 32M -flags +cgop -passlogfile "$log/$L-trailer"
          -x264-params "bframes=2:b-adapt=0:b-pyramid=none:keyint=30:min-keyint=30:scenecut=0:open-gop=0:cabac=1" "${BT709[@]}")
        ffmpeg -v error -y -i "$pic" -map 0:v:0 "${V[@]}" -pass 1 -an -f null /dev/null
        ffmpeg -v error -y -i "$pic" -i "$wav" -map 0:v:0 -map 1:a:0 "${V[@]}" -pass 2 -c:a aac -profile:a aac_low -b:a 384k -ar 48000 -ac 2 -shortest \
          -map_metadata -1 -map_chapters -1 -use_editlist 0 -movflags +faststart "out/store/trailer/Nearclip-trailer-$L.mp4"
        echo "✓ out/store/trailer/Nearclip-trailer-$L.mp4"
      fi
    fi
  done
done

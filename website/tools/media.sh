#!/bin/zsh
# Builds public/assets/media from promo/ and design/: the film (16:9 and 9:16, Korean and English) with posters, three moments of the film, the four apps,
# the social card and the icons. Needs ffmpeg and ImageMagick 7 (magick).
#   promo/make.sh               # the film (once)
#   promo/stores.sh             # the pictures, also the ones of the website
#   website/tools/media.sh      # then this
set -euo pipefail
cd "$(dirname "$0")/.."
SITE="$PWD"
ROOT="$(cd .. && pwd)"
OUT="$SITE/public/assets/media"
PROMO="$ROOT/promo/out"
mkdir -p "$OUT"
webp() { magick "$1" "${@:3}" -quality "${Q:-82}" -define webp:method=6 "$2"; }

for l in ko en; do
  # The film: the small editions, remuxed so playback starts before the whole file is in.
  ffmpeg -loglevel error -y -i "$PROMO/Nearclip-promo-$l-1080p.mp4" -c copy -movflags +faststart "$OUT/film-$l.mp4"
  ffmpeg -loglevel error -y -i "$PROMO/Nearclip-promo-$l-vertical.mp4" -c copy -movflags +faststart "$OUT/film-$l-v.mp4"
  webp "$PROMO/Nearclip-promo-$l-poster.png" "$OUT/poster-$l.webp"
  webp "$PROMO/Nearclip-promo-$l-vertical-poster.png" "$OUT/poster-$l-v.webp"
  for i in 1 2 3; do Q=80 webp "$PROMO/website/pair-$i-$l.png" "$OUT/pair-$i-$l.webp" -resize 2400x; done
  # The same history in the four apps, real screenshots.
  for a in mac win android ios; do Q=86 webp "$PROMO/website/app-$a-$l.png" "$OUT/app-$a-$l.webp" -resize x940; done
done

# The social card.
magick "$PROMO/website/og-en.png" -strip "$OUT/og-en.png"

# Icons and the photo the demo copies.
magick "$ROOT/design/out/nearclip-512.png" -strip "$OUT/icon-512.png"
magick "$ROOT/design/out/nearclip-512.png" -resize 64x64 -strip "$OUT/favicon-64.png"
magick "$ROOT/design/out/ios-1024.png" -resize 180x180 -strip "$OUT/apple-touch-icon.png"
cp "$ROOT/design/out/glyph-white.svg" "$OUT/glyph.svg"
Q=80 webp "$ROOT/promo/assets/lisbon.jpg" "$OUT/lisbon.webp" -resize 320x320^ -gravity center -extent 320x320
ls -la "$OUT"

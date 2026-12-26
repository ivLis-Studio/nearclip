#!/bin/bash
# Makes all pictures of all stores in one go, from the screenshots in out/screens (screens.json says which). What is not there yet is drawn as a stand-in.
#   promo/stores.sh                                             everything, in seven languages
#   promo/stores.sh --langs ko,en                               only some languages
#   promo/stores.sh --only app-store/mac,google-play            only some stores (the names are in stores/pictures.mjs)
#   promo/stores.sh --pictures here,qr                          only some pictures
#   promo/stores.sh --screens /tmp/empty --out /tmp/pictures    screenshots from another folder, where an empty one gives stand-ins only, and the pictures somewhere else
# Outputs in out/:
#   app-store/{iphone-69,iphone-63,ipad-13,mac}/<lang>/         App Store: 1320×2868, 1206×2622, 2064×2752, 2880×1800
#   google-play/{phone,tablet-7,tablet-10}/<lang>/              Google Play: 1440×2560, 1920×1080, 2560×1440, and feature/<lang>.png, 1024×500
#   store/screenshots/<lang>/, store/art/, store/trailer/       Microsoft Store: 3840×2160, the art, the first picture of the trailer
#   store/captions.json                                         the captions for the screenshots there
#   github/                                                     the banners of the README (3200×1200) and the preview for links (1280×640)
#   website/                                                    the pictures website/tools/media.sh needs
#   sheets/                                                     a contact sheet per store and language
# Every picture is checked: its size, no alpha channel, and that no text is cut, runs over or comes too near to the edge. When something is wrong it is said at
# the end, and the script fails. "look here, a word may be cut" is only a hint, with the place in pixels: in a screenshot letters touch something that stands over it, or an edge.
set -euo pipefail
cd "$(dirname "$0")"
[ -d node_modules/@fontsource-variable ] || npm install --silent
[ -d assets/symbols ] || swift tools/export-symbols.swift assets/symbols
[ film/icons.js -nt tools/make-icons.mjs ] || node tools/make-icons.mjs
exec node stores/build.mjs --sheets "$@"

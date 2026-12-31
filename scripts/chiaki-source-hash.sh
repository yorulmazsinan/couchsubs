#!/bin/sh
# SPDX-License-Identifier: AGPL-3.0-only
# libchiaki'nin neyden derlendiğinin özeti: chiaki-ng commit'i, third-party/patches ve verilen derleme betiği.
# build-chiaki-{ios,macos}.sh bunu dilimin yanına yazar (source.sha256); sürüm betikleri --if-changed ile karşılaştırır.
# Kullanım: scripts/chiaki-source-hash.sh scripts/build-chiaki-ios.sh
set -e
cd "$(dirname "$0")/.."
# git deposu olmayan bir CHIAKI_SRC'nin sürümü bilinemez: hiçbir damgayla eşleşmez, hep derlenir.
COMMIT=$(git -C "${CHIAKI_SRC:-third-party/chiaki-ng}" rev-parse HEAD 2>/dev/null) || COMMIT="bilinmiyor $(date +%s)"
FILES=$(shasum -a 256 third-party/patches/* "$1")
printf '%s\n%s\n' "$COMMIT" "$FILES" | shasum -a 256 | cut -d' ' -f1

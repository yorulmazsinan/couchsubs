#!/bin/sh
# SPDX-License-Identifier: AGPL-3.0-only
# chiaki-stale-av-packet.patch'i sınar (GitHub #1862): sahte konsol, yerel UDP üzerinden libchiaki'nin gerçek takion.c ve
# videoreceiver.c'sine kare gönderir, araya ~1400 sn eski bir paket sokar (bkz. stale_test.c). İki kez derlenir:
#   ONCE:  bu yama olmadan (eski paketten sonra görüntü donar; yalnız gösterilir)
#   SONRA: bütün yamalarla (her kare görüntüye ulaşmalı, değilse çıkış kodu 1)
# Yama ya da takion yamaları değiştiğinde çalıştırılır.
#
# Kullanım: tools/chiaki-sim/stale.sh [-v]
# Gerekenler: cc, patch, OpenSSL (OPENSSL_PREFIX; Mac'te Homebrew openssl@3); third-party/chiaki-ng (git submodule update --init).
set -e
cd "$(dirname "$0")/../.."
SRC=${CHIAKI_SRC:-third-party/chiaki-ng}
[ -f "$SRC/lib/src/takion.c" ] || { echo "chiaki-ng kaynağı yok: git submodule update --init third-party/chiaki-ng" >&2; exit 1; }
if [ -z "$OPENSSL_PREFIX" ] && [ -d /opt/homebrew/opt/openssl@3 ]; then OPENSSL_PREFIX=/opt/homebrew/opt/openssl@3; fi
MAC_LIBS=""
[ "$(uname)" = Darwin ] && MAC_LIBS="-framework CoreServices" # takion.c: Gestalt
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
mkdir "$WORK/stub"
: > "$WORK/stub/jerasure.h" # FEC sınamada yok (stale_test.c), başlığı yalnız frameprocessor.c istiyor
build() { # ağaç, ek bayrak
  mkdir "$WORK/$1"
  # Çalışma kopyasında yama uygulanmış olabilir (scripts/patch-chiaki.sh); alt modülün commit'indeki kaynak alınır.
  git -C "$SRC" archive HEAD lib | tar -x -C "$WORK/$1"
  for p in third-party/patches/chiaki-*.patch; do
    case "$1:$p" in once:*stale-av-packet*) continue ;; esac
    patch -d "$WORK/$1" -p1 -s -f < "$p"
  done
  L="$WORK/$1/lib/src"
  # shellcheck disable=SC2086
  cc -O1 -g -Wall $2 ${CFLAGS:-} -I "$WORK/$1/lib/include" -I "$WORK/stub" ${OPENSSL_PREFIX:+-I "$OPENSSL_PREFIX/include" -L "$OPENSSL_PREFIX/lib"} \
    tools/chiaki-sim/stale_test.c "$L/takion.c" "$L/takionsendbuffer.c" "$L/reorderqueue.c" "$L/gkcrypt.c" "$L/videoreceiver.c" \
    "$L/frameprocessor.c" "$L/packetstats.c" "$L/feedback.c" "$L/log.c" "$L/thread.c" "$L/stoppipe.c" "$L/time.c" "$L/sock.c" "$L/random.c" \
    -lcrypto -lpthread $MAC_LIBS -o "$WORK/stale-$1"
}
build once "" 2> "$WORK/once.log" || { cat "$WORK/once.log" >&2; exit 1; }
build sonra "-DPATCHED" 2> "$WORK/sonra.log" || { cat "$WORK/sonra.log" >&2; exit 1; }
echo "ONCE (chiaki-stale-av-packet yamasi yok)"
"$WORK/stale-once" "$@"
echo "SONRA (butun yamalar)"
"$WORK/stale-sonra" "$@"

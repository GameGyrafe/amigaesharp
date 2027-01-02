#!/usr/bin/env bash
# Downloads the pinned AROS pc nightly boot ISO for esharp run/test --target aros|aros-i386 --aros-vm, checks its sha256 and
# makes the test copy of it in a per-user cache: the same ISO with a startup hook (S:User-Startup) and a boot menu that starts
# AROS at once with its debug output on the serial port. AROS is open source (AROS Public License); the ISO is never committed
# or shipped, only fetched. See tools/arosvm/README.md.
#
#   tools/arosvm/fetch-aros.sh x86_64|i386 [--archive <AROS-...-boot-iso.zip>]
#
# --archive: a copy of the pinned zip you already have (nightlies are rotated out of SourceForge after some weeks); its sha256
# must still match the pin.
# Cache (ESHARP_AROS_VM, default ${XDG_CACHE_HOME:-~/.cache}/esharp/arosvm): <arch>/aros-test.iso, <arch>/pin.txt.
# Needs curl, unzip and docker (xorriso runs in a throwaway container of the pinned debian image; it needs network for apt).
set -euo pipefail

arch=${1:-}
shift || true
archive=
while [ $# -gt 0 ]; do
  case "$1" in
    --archive) archive=${2:?--archive needs a file}; shift 2 ;;
    *) echo "unknown option $1" >&2; exit 2 ;;
  esac
done
# The pins: the pc boot ISO nightlies (the same SourceForge nightly2 folder as docker/aros-hosted).
case "$arch" in
  x86_64) date=20270101; sha=a17fa9d80e2fafea45ad6a182da0f5a14896fae92c3361de84f2f73fda6ce6be ;;
  i386)   date=20270101; sha=a29fe511507252b29641d39175c2161810773dc631f43f511833aae8b2779b58 ;;
  *) echo "usage: $0 x86_64|i386 [--archive <zip>]" >&2; exit 2 ;;
esac
base=debian@sha256:734a72b3d6142a71993b4bc580ca01d8ca687f77a2c422d96a961d3376b179bc
zip=AROS-$date-pc-$arch-boot-iso.zip
url="https://downloads.sourceforge.net/project/aros/nightly2/$date/Binaries/$zip"

root=${ESHARP_AROS_VM:-${XDG_CACHE_HOME:-$HOME/.cache}/esharp/arosvm}
root=${root/#\~/$HOME}
dest="$root/$arch"
pin="pc-$arch $date $sha"
if [ -f "$dest/aros-test.iso" ] && [ "$(cat "$dest/pin.txt" 2>/dev/null)" = "$pin" ]; then
  echo "AROS pc-$arch $date is already in $dest"; exit 0
fi

mkdir -p "$root"
work=$(mktemp -d "$root/.fetch.XXXXXX")
trap 'rm -rf "$work"' EXIT
if [ -n "$archive" ]; then cp "$archive" "$work/$zip"
else echo "Downloading $url"; curl -fsSL -o "$work/$zip" "$url"; fi
got=$(sha256sum "$work/$zip" | cut -d' ' -f1)
if [ "$got" != "$sha" ]; then
  echo "sha256 mismatch for $zip: expected $sha, got $got" >&2
  exit 1
fi
mkdir "$work/zip"
unzip -q "$work/$zip" -d "$work/zip"
iso=$(find "$work/zip" -name 'aros-pc-*.iso' | head -n 1)
[ -n "$iso" ] || { echo "unexpected archive layout: no aros-pc-*.iso" >&2; exit 1; }
mv "$iso" "$work/orig.iso"
rm -rf "$work/zip" "$work/$zip"

# The hook: at the end of the Startup-Sequence (before Wanderer) it runs ESTEST:autorun if the test CD is in the second drive.
cat > "$work/User-Startup" <<'EOF'
;BEGIN ESHARP-TEST (E# aros test harness hook, see tools/arosvm/README.md in the E# repo)
Assign >NIL: ESTEST: EXISTS
If NOT WARN
  If EXISTS ESTEST:autorun
    Execute ESTEST:autorun
  EndIf
EndIf
;END ESHARP-TEST
EOF

# In the container (remaster.sh): the boot menu with debug=serial and no wait, the hook as S:User-Startup, the boot records
# replayed.
cp "$(dirname "$0")/remaster.sh" "$work/remaster.sh"
docker run --rm -v "$work:/w" "$base" sh /w/remaster.sh "$(id -u):$(id -g)"
[ -s "$work/aros-test.iso" ] || { echo "xorriso did not write the test ISO" >&2; exit 1; }

rm -rf "$dest"
mkdir -p "$dest"
mv "$work/aros-test.iso" "$work/grub.cfg" "$dest/"
echo "$pin" > "$dest/pin.txt"
echo "AROS pc-$arch $date (test copy) is in $dest (use: esharp run|test <sample> --target $( [ "$arch" = x86_64 ] && echo aros || echo aros-i386 ) --aros-vm)"

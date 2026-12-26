#!/usr/bin/env bash
# Prints the expected "ok" counts of the hardware pack, one "<key> <count>" line per placeholder in RunAll, taken from a host run of
# each sample (esharp test <sample> on the PC, "Host: N ok, 0 FAIL"), so they cannot go stale when a sample gains checks.
# A placeholder is @ok:SAMPLE@ or @ok:SAMPLE ARGUMENTS@ (the same arguments RunAll gives the program). Where the emulated A1200 gives
# another count than the host (a check that needs the Amiga, or one that is skipped), tools/hwpack/count-overrides.txt names the
# program, the number and the host count it was made against (counts.sh stops if the host count changes), with the reason. build.sh substitutes the result into the pack's RunAll.
# Usage: tools/hwpack/counts.sh [RunAll template]   (default: the RunAll next to this script)
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
cd "$root"
tpl="${1:-$here/RunAll}"
grep -o '@ok:[^@]*@' "$tpl" | sort -u | while read -r ph; do
  key="${ph#@ok:}"; key="${key%@}"
  sample="${key%% *}"; args=""; [ "$sample" != "$key" ] && args="${key#* }"
  row=""; [ -f "$here/count-overrides.txt" ] && row="$(awk -F'|' -v k="$key" '$1 !~ /^#/ && $1 == k { print $2 "|" $3 }' "$here/count-overrides.txt" | head -1)"
  ov="${row%%|*}"; hostwas="${row#*|}"
  if [ -n "$args" ]; then out="$(dotnet run --project src/ESharp.Cli -- test "samples/$sample" --args "$args" 2>&1)"
  else out="$(dotnet run --project src/ESharp.Cli -- test "samples/$sample" 2>&1)"; fi
  n="$(echo "$out" | sed -nE 's/^Host: ([0-9]+) ok, 0 FAIL.*/\1/p' | tail -1)"
  [ -n "$n" ] || { echo "counts.sh: no host count for samples/$sample ${args}:" >&2; echo "$out" | tail -5 >&2; exit 1; }
  if [ -n "$ov" ]; then
    # The override was made against one host count; if the sample has changed since, the override may be wrong: stop.
    [ "$n" = "$hostwas" ] || { echo "counts.sh: samples/$sample now has $n host ok lines, the override for '$key' was made against $hostwas. Re-check it in an emulator run and update count-overrides.txt (override and host count)." >&2; exit 1; }
    n="$ov"
  fi
  echo "$key $n"
done

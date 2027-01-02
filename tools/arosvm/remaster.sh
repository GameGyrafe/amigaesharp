#!/bin/sh
# Runs inside a throwaway debian container (fetch-aros.sh): makes /w/aros-test.iso from /w/orig.iso.
# The boot menu keeps only the ISO's first entry (native graphics) with debug=serial added (the kernel's debug output, and so
# RawPutChar, goes to the first serial port) and no wait; S:User-Startup is the test hook /w/User-Startup. Only the BIOS El
# Torito boot entry of the ISO is kept (its commands as xorriso reports them, up to the first "next"): QEMU's SeaBIOS boots the
# CD through it. The EFI entry and the hybrid MBR/GPT/APM of the x86_64 ISO are dropped (replaying them fails: xorriso finds
# overlapping GPT partitions).
#   sh remaster.sh <uid:gid>
set -eu
apt-get update -qq >/dev/null
apt-get install -y -qq --no-install-recommends xorriso >/dev/null 2>&1
cd /w
xorriso -osirrox on -indev orig.iso -extract /boot/grub/grub.cfg grub.orig >/dev/null 2>&1
awk '
  /^menuentry / && !seen { seen = 1; inside = 1; print "set timeout=0"; print "set default=0"; print "menuentry \"E# test\" {"; next }
  inside && /^}/ { print; inside = 0; next }
  inside && /^ *multiboot2? / { print $0 " debug=serial"; next }
  inside { print }
' grub.orig > grub.cfg
grep -q debug=serial grub.cfg
xorriso -indev orig.iso -report_el_torito cmd 2>/dev/null \
  | awk '/any next/ { exit } /cat_path=|bin_path=|platform_id=|emul_type=|load_size=|boot_info_table=|grub2_boot_info=/' > boot.opts
grep -q bin_path= boot.opts
xorriso -indev orig.iso -outdev aros-test.iso -options_from_file boot.opts \
  -map grub.cfg /boot/grub/grub.cfg -map User-Startup /S/User-Startup -chmod 0444 /S/User-Startup -- >/dev/null 2>&1
chown "$1" aros-test.iso grub.cfg grub.orig boot.opts

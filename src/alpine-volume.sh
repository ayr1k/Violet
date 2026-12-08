# Only the newly allocated, stamped disk is exposed to this offline formatting guest.
set -eu
test ! -e /dev/vdb
test "$(head -c 39 /dev/vda)" = 'VIOLET:@DISK@'
apk --no-network add e2fsprogs >/dev/null
dd if=/dev/zero of=/dev/vda bs=512 count=1 2>/dev/null
mkfs.ext4 -F -m 0 -q -L VioletVolume /dev/vda
mount -t ext4 /dev/vda /mnt
test -d /mnt/lost+found
umount /mnt
sync
echo Violet-volume-ready

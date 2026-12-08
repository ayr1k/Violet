# Executed in a temporary Alpine virt guest with no network or user volumes.
# The only writable disk was freshly created by this invocation.
set -eu
test "$(head -c 39 /dev/vda)" = 'VIOLET:@DISK@'
test ! -e /dev/vdb
test -d /media/sr0/apks
apk --no-network add e2fsprogs >/dev/null
dd if=/dev/zero of=/dev/vda bs=512 count=1 2>/dev/null
mkfs.ext4 -q -F -m 0 -L VioletRoot /dev/vda
mount -t ext4 /dev/vda /mnt
apk --no-network --root /mnt --keys-dir /etc/apk/keys --repository /media/sr0/apks --initdb add alpine-base e2fsprogs e2fsprogs-extra >/dev/null
mkdir -p /mnt/lib/modules /mnt/usr/local/sbin /mnt/media/sr0
cp -a /lib/modules/"$(uname -r)" /mnt/lib/modules/
cp -a /etc/apk/keys/. /mnt/etc/apk/keys/
echo '/media/sr0/apks' > /mnt/etc/apk/repositories
echo violet > /mnt/etc/hostname
cat > /mnt/etc/fstab <<'FSTAB'
/dev/vda / ext4 rw,noatime 0 1
/dev/sr0 /media/sr0 iso9660 ro,nofail 0 0
FSTAB
for level in sysinit boot shutdown; do
    for item in /etc/runlevels/$level/*; do
        svc=$(basename "$item")
        [ "$svc" = modloop ] && continue
        [ -x "/mnt/etc/init.d/$svc" ] || continue
        ln -sf "/etc/init.d/$svc" "/mnt/etc/runlevels/$level/$svc"
    done
done
for svc in localmount fsck root hwclock; do
    if [ -x "/mnt/etc/init.d/$svc" ]; then
        ln -sf "/etc/init.d/$svc" "/mnt/etc/runlevels/boot/$svc"
    fi
done
if [ -x /mnt/etc/init.d/acpid ]; then
    ln -sf /etc/init.d/acpid /mnt/etc/runlevels/default/acpid
fi
# Local console only, like the live image. No NIC or remote login daemon.
chroot /mnt /usr/bin/passwd -d root
printf '\nViolet Alpine  |  Local console\nLocal login: root. Use passwd to set a password.\n\n' > /mnt/etc/issue
cat > /mnt/usr/local/sbin/violet-start <<'VIOLET'
#!/bin/sh
if [ "$(awk '$2=="/"{print $3}' /proc/mounts)" = ext4 ]; then
    resize2fs /dev/vda >/var/log/violet-resize.log 2>&1
fi
grep -qw violet.job=1 /proc/cmdline || exit 0
modprobe qemu_fw_cfg
job=/sys/firmware/qemu_fw_cfg/by_name/opt/violet/raw
if [ -r "$job" ]; then
    exec /bin/sh "$job" </dev/null >/dev/ttyS0 2>&1
fi
VIOLET
chmod 755 /mnt/usr/local/sbin/violet-start
# A batch boot runs a host-supplied, in-memory job and never types credentials.
echo '::once:/usr/local/sbin/violet-start' >> /mnt/etc/inittab
test -x /mnt/sbin/init
sync
umount /mnt
echo Violet-Alpine-ready

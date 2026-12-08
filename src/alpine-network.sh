# QEMU user-mode networking has one guest NIC per managed instance.
# A network failure must not disable local management or block boot indefinitely.
modprobe virtio_net
for n in $(seq 1 30); do
    [ -e /sys/class/net/eth0 ] && break
    sleep 0.1
done
ip link set eth0 up && timeout 8 udhcpc -q -n -t 3 -T 2 -i eth0 || echo 'Violet: DHCP failed'

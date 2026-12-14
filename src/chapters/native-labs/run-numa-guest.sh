#!/bin/sh
set -eu

if [ "$#" -ne 2 ] || [ ! -r "$1" ] || [ ! -x "$2" ]; then
    echo 'Usage: sh run-numa-guest.sh /path/to/linux-bzImage /path/to/static-busybox' >&2
    exit 2
fi
kernel=$1
busybox=$2
here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
work=$(mktemp -d "${TMPDIR:-/tmp}/book-numa.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
mkdir -p "$work/tree/bin" "$work/tree/proc" "$work/tree/sys" "$work/tree/dev"
cp "$busybox" "$work/tree/bin/busybox"
ln -s busybox "$work/tree/bin/sh"
cc -O2 -std=c11 -Wall -Wextra -Werror -static "$here/numa-placement.c" -o "$work/tree/bin/numa-placement"
cat > "$work/tree/init" <<'INIT'
#!/bin/sh
/bin/busybox mount -t proc proc /proc
/bin/busybox mount -t sysfs sys /sys
echo '=== BOOK NUMA LAB START ==='
/bin/busybox uname -r
printf 'guest node distance row 0: '
/bin/busybox cat /sys/devices/system/node/node0/distance
printf 'guest node distance row 1: '
/bin/busybox cat /sys/devices/system/node/node1/distance
/bin/numa-placement
result=$?
echo "=== BOOK NUMA LAB EXIT $result ==="
/bin/busybox poweroff -f
INIT
chmod 755 "$work/tree/init"
(cd "$work/tree" && find . -print | cpio -o -H newc 2>/dev/null | gzip -9 > "$work/initrd.gz")
# These are guest NUMA domains backed by memory in one host process.
qemu-system-x86_64 -accel tcg,thread=multi -cpu max \
    -smp 2,sockets=2,cores=1,threads=1 -m 512M \
    -object memory-backend-ram,id=ram0,size=256M \
    -object memory-backend-ram,id=ram1,size=256M \
    -numa node,nodeid=0,cpus=0,memdev=ram0 \
    -numa node,nodeid=1,cpus=1,memdev=ram1 \
    -numa dist,src=0,dst=1,val=21 \
    -kernel "$kernel" -initrd "$work/initrd.gz" \
    -append 'console=ttyS0 rdinit=/init numa_balancing=disable transparent_hugepage=never quiet' \
    -display none -monitor none -serial stdio -nic none -no-reboot

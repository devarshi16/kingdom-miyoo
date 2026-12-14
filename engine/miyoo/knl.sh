#!/bin/sh
# Kingdom New Lands (KNL port) - OnionOS launcher. Run by the .port shortcut via launch_standalone.sh,
# or by hand over SSH: ./knl.sh [extra knl.exe args, e.g. --frames 600 --shot-every 300 --shots logs]
set -eu
cd "$(dirname "$0")"
D="$PWD"
mkdir -p "$D/logs" "$D/save"
export HOME="$D"
export LD_PRELOAD="/config/lib/libcam_os_wrapper.so"
export LD_LIBRARY_PATH="$D/lib:/config/lib:/customer/lib:/lib"
export MONO_PATH="$D/mono/lib/mono/4.5"
export MONO_GC_PARAMS=major=marksweep,nursery-size=16m
export KNL_CONTROLS=gamepad
export KNL_VISUALS="${KNL_VISUALS:-lite}"
export KNL_WALLET="${KNL_WALLET:-counter}"

SYSTEM_DIR="${ONION_SYSTEM_DIR:-/mnt/SDCARD/.tmp_update}"
CPU_CLOCK="$SYSTEM_DIR/bin/cpuclock"
GOV_FILE="/sys/devices/system/cpu/cpu0/cpufreq/scaling_governor"
[ -e "$GOV_FILE" ] || GOV_FILE="/sys/devices/system/cpu/cpufreq/policy0/scaling_governor"
TARGET_MHZ="${KNL_CPU_MHZ:-1500}"
ORIG_CLK=""
ORIG_GOV=""
CLK_CHANGED=0
CHILD_PID=""

cleanup() {
  rc=$?
  trap - EXIT INT TERM
  if [ -n "$CHILD_PID" ] && kill -0 "$CHILD_PID" 2>/dev/null; then
    kill -TERM "$CHILD_PID" 2>/dev/null || true
    wait "$CHILD_PID" 2>/dev/null || true
  fi
  if [ "$CLK_CHANGED" = 1 ]; then
    if [ -x "$CPU_CLOCK" ] && [ -n "$ORIG_CLK" ]; then
      "$CPU_CLOCK" "$ORIG_CLK" >/dev/null 2>&1 || true
    fi
    if [ -w "$GOV_FILE" ] && [ -n "$ORIG_GOV" ]; then
      printf '%s\n' "$ORIG_GOV" >"$GOV_FILE" 2>/dev/null || true
    fi
  fi
  exit "$rc"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

boost_cpu() {
  if [ "$CLK_CHANGED" = 1 ] || [ "$TARGET_MHZ" = "off" ] || [ ! -x "$CPU_CLOCK" ]; then
    return 0
  fi
  ORIG_CLK=$("$CPU_CLOCK" 2>/dev/null || true)
  ORIG_GOV=$(cat "$GOV_FILE" 2>/dev/null || true)
  # When ondemand is active, cpuclock reports the instantaneous idle step (e.g. 400 MHz);
  # restore to at least stock 1200 MHz before handing control back to the governor.
  case "$ORIG_CLK" in
    ''|*[!0-9]*) ORIG_CLK="" ;;
    *)
      if [ "$ORIG_GOV" = "ondemand" ] && [ "$ORIG_CLK" -lt 1200 ]; then
        ORIG_CLK=1200
      fi
      CLK_CHANGED=1
      "$CPU_CLOCK" "$TARGET_MHZ" >/dev/null 2>&1 || true
      ;;
  esac
}

boost_cpu

# Check the public runtime and any completed owned-data installation. On a new SD
# card, the importer reads the unmodified Kingdom_Data folder copied by the owner.
IMPORTER="$D/importer/NativeImporter.exe"
[ -f "$IMPORTER" ] || { echo "Importer missing; re-extract the complete release ZIP." > "$D/logs/prepare.log"; exit 1; }
if ! "$D/mono/bin/mono-sgen" "$IMPORTER" --root "$D" --check > "$D/logs/prepare-check.log" 2>&1; then
  "$D/mono/bin/mono-sgen" "$IMPORTER" --root "$D" --window > "$D/logs/prepare.log" 2>&1 || exit "$?"
fi
cd managed
RUN_TARGET="knl.dll"
[ -f "$RUN_TARGET" ] || RUN_TARGET="knl.exe" # compatibility with pre-1.1 local builds
[ -f "$RUN_TARGET" ] || { echo "Port host missing; reinstall the complete release." > "$D/logs/knl.log"; exit 1; }
"$D/mono/bin/mono-sgen" "$RUN_TARGET" --data "$D/data" --save "$D/save" --boot --window --max-dt 0.05 "$@" \
  > "$D/logs/knl.log" 2>&1 &
CHILD_PID=$!
wait "$CHILD_PID"
rc=$?
CHILD_PID=""
exit "$rc"

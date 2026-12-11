#!/bin/bash
# Prints the UDID of an available simulator on the newest iOS runtime.
#   scripts/pick-simulator.sh          an iPad (prefers iPad Pro 13-inch)
#   scripts/pick-simulator.sh iPhone   an iPhone (prefers a 6.3-inch iPhone 17 Pro or 16 Pro)
set -euo pipefail
KIND="${1:-iPad}" xcrun simctl list devices available --json | python3 -c '
import json, os, sys, re
kind = os.environ["KIND"]
data = json.load(sys.stdin)["devices"]
def ver(rt):
    m = re.search(r"iOS-(\d+)-(\d+)", rt)
    return (int(m.group(1)), int(m.group(2))) if m else (0, 0)
runtimes = sorted((rt for rt in data if "iOS" in rt and ver(rt)[0] >= 26), key=ver, reverse=True)
for rt in runtimes:
    devices = [d for d in data[rt] if d["name"].startswith(kind)]
    if not devices:
        continue
    if kind == "iPad":
        preferred = [d for d in devices if "Pro" in d["name"] and "13" in d["name"]]
    else:
        preferred = [d for d in devices if re.fullmatch(r"iPhone 1[6-9] Pro", d["name"])]
    print((preferred or devices)[0]["udid"]); sys.exit(0)
sys.exit("No " + kind + " simulator with iOS 26 or later")
'

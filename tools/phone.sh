#!/usr/bin/env bash
# Dev helpers for a phone paired with deploy.ps1 (Device Portal).
#   tools/phone.sh launch          start the app
#   tools/phone.sh log [lines]     print the end of the app's ymusic.log
# W10M_PHONE = the phone's address (default 192.168.4.56).
set -euo pipefail
PHONE="${W10M_PHONE:-192.168.4.56}"
JAR="$LOCALAPPDATA/W10MLuna/portal.cookies"
BASE="https://$PHONE"
FULL="$(curl -sk -m 20 -b "$JAR" "$BASE/api/app/packagemanager/packages" | grep -o '"PackageFullName" *: *"YMusic\.W10M[^"]*"' | head -1 | sed 's/.*: *"//; s/"$//')"
[ -n "$FULL" ] || { echo "YMusic is not installed, or the pairing lapsed." >&2; exit 1; }
case "${1:-log}" in
  launch)
    FAMILY="$(echo "$FULL" | sed 's/_[0-9.]*_[a-z0-9]*__/_/')"
    CSRF="$(grep -i 'CSRF-Token' "$JAR" | awk '{print $NF}' | tail -1)"
    curl -sk -m 20 -b "$JAR" -H "X-CSRF-Token: $CSRF" -H "Content-Length: 0" -X POST \
      "$BASE/api/taskmanager/app?appid=$(printf '%s' "$FAMILY!App" | base64 -w0)&package=$(printf '%s' "$FULL" | base64 -w0)" -w 'launch http=%{http_code}\n'
    ;;
  log)
    curl -sk -m 30 -b "$JAR" "$BASE/api/filesystem/apps/file?knownfolderid=LocalAppData&packagefullname=$FULL&filename=ymusic.log&path=%5C%5CLocalState" | tail -n "${2:-60}"
    ;;
  *) echo "usage: phone.sh launch|log [lines]" >&2; exit 2 ;;
esac

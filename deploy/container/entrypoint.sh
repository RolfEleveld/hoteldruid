#!/bin/sh
# The image runs the desk as app. A bind-mounted hotel folder is often owned by
# the host user, so make /data and its existing contents writable before
# dropping privileges.
set -eu
data="${HOTELDRUID_DATAROOT:-/data}"
mkdir -p "$data"

ready_for_app() {
  su-exec app sh -c '
    test -w "$1" && test -x "$1" || exit 1
    blocked="$(find "$1" \( ! -writable -o \( -type d ! -executable \) \) -print 2>/dev/null | head -n 1)"
    test -z "$blocked"
  ' sh "$data"
}

if ! ready_for_app; then
  if ! chown -R app:app "$data"; then
    echo "Could not change ownership of $data."
  fi
  if ! ready_for_app; then
    echo "$data is not writable by app."
    exit 1
  fi
fi

exec su-exec app dotnet HotelDruid.Api.dll "$@"

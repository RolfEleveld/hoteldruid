#!/bin/sh
# The image runs the desk as app. A bind-mounted hotel folder is often owned by
# the host user, so make /data writable before dropping privileges.
set -eu
data="${HOTELDRUID_DATAROOT:-/data}"
mkdir -p "$data"

writable_by_app() {
  su-exec app sh -c 'test -w "$1" && test -x "$1"' sh "$data"
}

if ! writable_by_app; then
  if ! chown -R app:app "$data"; then
    echo "Could not change ownership of $data."
  fi
  if ! writable_by_app; then
    echo "$data is not writable by app."
    exit 1
  fi
fi

exec su-exec app dotnet HotelDruid.Api.dll "$@"

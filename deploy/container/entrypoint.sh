#!/bin/sh
# The image runs the desk as app. A bind-mounted hotel folder is often owned by
# the host user, so make /data and its existing contents writable before
# dropping privileges.
set -eu
data="${HOTELDRUID_DATAROOT:-/data}"
mkdir -p "$data"

ready_for_app() {
  # Ask the app user itself. A failed check is not ready.
  su-exec app sh -c '
    walk() {
      path="$1"
      if [ -d "$path" ]; then
        test -w "$path" && test -x "$path" || return 1
        for child in "$path"/* "$path"/.[!.]* "$path"/..?*; do
          if [ -e "$child" ] || [ -L "$child" ]; then
            walk "$child" || return 1
          fi
        done
      else
        test -w "$path" || return 1
      fi
      return 0
    }
    walk "$1"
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

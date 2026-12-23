#!/bin/sh
# The image runs the desk as app. A bind-mounted hotel folder is often owned by
# the host user, so make /data and its existing contents usable before
# dropping privileges.
set -eu
data="${HOTELDRUID_DATAROOT:-/data}"
mkdir -p "$data"

repair_owned_modes() {
  # Repair a folder before listing it. An unreadable folder cannot be walked,
  # and chown does not change mode bits. Globs keep a newline in a name intact.
  su-exec app sh -c '
    repair_tree() {
      path="$1"
      if [ -L "$path" ]; then
        return 0
      fi
      if [ -d "$path" ]; then
        chmod u+rwx "$path" 2>/dev/null || true
        for child in "$path"/* "$path"/.[!.]* "$path"/..?*; do
          if [ -e "$child" ] || [ -L "$child" ]; then
            repair_tree "$child"
          fi
        done
      elif [ -f "$path" ]; then
        chmod u+rw "$path" 2>/dev/null || true
      fi
    }
    repair_tree "$1"
  ' sh "$data"
}

ready_for_app() {
  # Ask the app user itself. A folder that cannot be listed is not ready.
  # Symlinks are not followed, so a loop or a broken link cannot stop startup.
  su-exec app sh -c '
    ready_tree() {
      path="$1"
      if [ -L "$path" ]; then
        return 0
      fi
      if [ -d "$path" ]; then
        test -r "$path" && test -w "$path" && test -x "$path" || return 1
        for child in "$path"/* "$path"/.[!.]* "$path"/..?*; do
          if [ -e "$child" ] || [ -L "$child" ]; then
            ready_tree "$child" || return 1
          fi
        done
      elif [ -e "$path" ]; then
        test -r "$path" && test -w "$path" || return 1
      fi
      return 0
    }
    ready_tree "$1"
  ' sh "$data"
}

if ! ready_for_app; then
  if ! chown -R app:app "$data"; then
    echo "Could not change ownership of $data."
  fi
  repair_owned_modes
  if ! ready_for_app; then
    echo "$data is not writable by app."
    exit 1
  fi
fi

exec su-exec app dotnet HotelDruid.Api.dll "$@"

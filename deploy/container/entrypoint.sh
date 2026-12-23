#!/bin/sh
# The image runs the desk as app. A bind-mounted hotel folder is often owned by
# the host user, so make /data and its existing contents usable before
# dropping privileges.
set -eu
data="${HOTELDRUID_DATAROOT:-/data}"
mkdir -p "$data"

# Hotel data is live desk data. A file or folder the app owns but cannot read
# or write is not repaired by chown, and the desk must list and update it.
repair_owned_modes() {
  su-exec app sh -c '
    listing="$(find "$1" ! -type l -print)" || exit 0
    printf "%s\n" "$listing" | while IFS= read -r path; do
      [ -n "$path" ] || continue
      if [ -d "$path" ]; then
        chmod u+rwx "$path" 2>/dev/null || true
      elif [ -f "$path" ]; then
        chmod u+rw "$path" 2>/dev/null || true
      fi
    done
  ' sh "$data"
}

ready_for_app() {
  # Ask the app user itself. A failed listing or check is not ready.
  # Symlinks are not followed, so a loop or a broken link cannot stop startup.
  su-exec app sh -c '
    listing="$(find "$1" -print)" || exit 1
    while IFS= read -r path; do
      [ -n "$path" ] || continue
      if [ -L "$path" ]; then
        continue
      fi
      if [ -d "$path" ]; then
        test -r "$path" && test -w "$path" && test -x "$path" || exit 1
      elif [ -e "$path" ]; then
        test -r "$path" && test -w "$path" || exit 1
      fi
    done <<EOF
$listing
EOF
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

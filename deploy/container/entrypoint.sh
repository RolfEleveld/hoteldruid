#!/bin/sh
# The image runs the desk as app. A bind-mounted hotel folder is often owned by
# the host user, so fix /data before dropping privileges.
set -eu
data="${HOTELDRUID_DATAROOT:-/data}"
mkdir -p "$data"
chown -R app:app "$data"
exec su-exec app dotnet HotelDruid.Api.dll "$@"

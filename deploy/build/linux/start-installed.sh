#!/bin/sh
# Start the build manager.json records as installed. Used at boot.
set -eu

if [ -n "${HOTELDRUID_MANAGER_ROOT:-}" ]; then
  ROOT="$HOTELDRUID_MANAGER_ROOT"
elif [ -f /var/lib/hoteldruid/manager/manager.json ]; then
  ROOT=/var/lib/hoteldruid
elif [ -f "$HOME/.hoteldruid/var/manager/manager.json" ]; then
  ROOT="$HOME/.hoteldruid/var"
elif [ -f "$HOME/.hoteldruid/manager/manager.json" ]; then
  ROOT="$HOME/.hoteldruid"
else
  ROOT=/var/lib/hoteldruid
fi
MANAGER_JSON="$ROOT/manager/manager.json"
HOUSE="${1:-desk}"

if [ ! -f "$MANAGER_JSON" ]; then
  echo "manager.json was not found at $MANAGER_JSON"
  exit 1
fi

LABEL="$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); h=[x for x in d["houses"] if x["name"]==sys.argv[2]][0]; print(h["installedLabel"])' "$MANAGER_JSON" "$HOUSE")"
DATA="$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); h=[x for x in d["houses"] if x["name"]==sys.argv[2]][0]; print(h["dataFolder"])' "$MANAGER_JSON" "$HOUSE")"
HTTP="$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); h=[x for x in d["houses"] if x["name"]==sys.argv[2]][0]; print(h["httpPort"])' "$MANAGER_JSON" "$HOUSE")"
HTTPS="$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); h=[x for x in d["houses"] if x["name"]==sys.argv[2]][0]; print(h.get("httpsPort") or 0)' "$MANAGER_JSON" "$HOUSE")"
CERT="$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); print(d.get("certificatePath") or "")' "$MANAGER_JSON")"
KEY="$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); print(d.get("certificateKeyPath") or "")' "$MANAGER_JSON")"

DIR="$ROOT/versions/$LABEL"
if [ ! -x "$DIR/HotelDruid.Api" ] && [ ! -f "$DIR/HotelDruid.Api.dll" ]; then
  echo "Installed build $LABEL was not found in $DIR"
  exit 1
fi

export HOTELDRUID_DATAROOT="$DATA"
export HOTELDRUID_LOGDIR="$(dirname "$DATA")/logs"
export HOTELDRUID_MANAGER_ROOT="$ROOT"
export ASPNETCORE_ENVIRONMENT=Production
if [ -n "$CERT" ] && [ "$HTTPS" != "0" ]; then
  export HOTELDRUID_CERT_PATH="$CERT"
  export ASPNETCORE_Kestrel__Certificates__Default__Path="$CERT"
  case "$CERT" in
    *.crt|*.pem|*.cer)
      if [ -n "$KEY" ]; then
        export HOTELDRUID_CERT_KEY_PATH="$KEY"
        export ASPNETCORE_Kestrel__Certificates__Default__KeyPath="$KEY"
      fi
      ;;
  esac
  export ASPNETCORE_URLS="http://127.0.0.1:${HTTP};https://127.0.0.1:${HTTPS}"
else
  export ASPNETCORE_URLS="http://127.0.0.1:${HTTP}"
fi

mkdir -p "$DATA" "$HOTELDRUID_LOGDIR"
cd "$DIR"
if [ -x ./HotelDruid.Api ]; then
  exec ./HotelDruid.Api
fi
exec dotnet HotelDruid.Api.dll

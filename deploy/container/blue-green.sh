#!/bin/sh
# Blue-green update for the hotel container behind nginx.
# The new container starts in standby, nginx moves to it, the old container stops,
# and the new container leaves standby.
set -eu

ROOT="$(CDPATH= cd -- "$(dirname "$0")" && pwd)"
COMPOSE_DIR="$ROOT/compose"
NGINX_CONF="$COMPOSE_DIR/nginx/default.conf"
VERSION_URL="${HOTELDRUID_VERSION_URL:-https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest/version.json}"
PROJECT="${COMPOSE_PROJECT_NAME:-hoteldruid}"
DATA="${HOTELDRUID_DATA:-hoteldruid_data}"

need() { command -v "$1" >/dev/null 2>&1 || { echo "$1 is required."; exit 1; }; }
need docker
need curl
need python3

running() { docker ps --format '{{.Names}}' | grep -qx "$1"; }
exists() { docker ps -a --format '{{.Names}}' | grep -qx "$1"; }

resolve_data() {
  case "$1" in
    /*)
      printf '%s\n' "$1"
      ;;
    ./*|../*|*/*)
      dir="$(dirname "$1")"
      base="$(basename "$1")"
      mkdir -p "$dir"
      printf '%s\n' "$(CDPATH= cd -- "$dir" && pwd)/$base"
      ;;
    *)
      if [ -d "$1" ]; then
        printf '%s\n' "$(CDPATH= cd -- "$1" && pwd)"
      else
        printf '%s\n' "$1"
      fi
      ;;
  esac
}

shared_network() {
  python3 - "$1" "$2" <<'PY'
import json, subprocess, sys

def networks(name):
    if not name:
        return []
    raw = subprocess.check_output(["docker", "inspect", name], text=True)
    info = json.loads(raw)[0]
    return list((info.get("NetworkSettings") or {}).get("Networks") or {})

proxy = networks(sys.argv[1])
live = set(networks(sys.argv[2]))
shared = [name for name in proxy if name in live]
if shared:
    print(shared[0])
elif proxy:
    print(proxy[0])
elif live:
    print(next(iter(live)))
PY
}

current_upstream() {
  python3 - "$NGINX_CONF" <<'PY'
import pathlib, re, sys
text = pathlib.Path(sys.argv[1]).read_text()
match = re.search(r'proxy_pass http://([^:/]+):8080;', text)
print(match.group(1) if match else "")
PY
}

point_proxy() {
  target="$1"
  python3 - "$NGINX_CONF" "$target" <<'PY'
import pathlib, re, sys
path = pathlib.Path(sys.argv[1])
target = sys.argv[2]
text = path.read_text()
new, count = re.subn(r'proxy_pass http://[^:/]+:8080;', f'proxy_pass http://{target}:8080;', text)
if count < 1:
    raise SystemExit('The nginx config has no hotel upstream.')
# Write in place. A bind-mounted file cannot be replaced by rename.
path.write_text(new)
PY
  docker exec HotelDruid-proxy nginx -t
  docker exec HotelDruid-proxy nginx -s reload
}

proxy_healthy() {
  curl -kfsS https://127.0.0.1/health >/dev/null 2>&1 || curl -fsS http://127.0.0.1/health >/dev/null 2>&1
}

restore_proxy() {
  if [ -n "${PREVIOUS_UPSTREAM:-}" ]; then
    if ! point_proxy "$PREVIOUS_UPSTREAM"; then
      echo "nginx could not be pointed back at $PREVIOUS_UPSTREAM."
    fi
  fi
}

remove_incoming() {
  if [ -n "${INCOMING_NAME:-}" ]; then
    docker rm -f "$INCOMING_NAME" >/dev/null 2>&1 || true
  fi
}

DATA="$(resolve_data "$DATA")"

WORKDIR="$(mktemp -d)"
trap 'rm -rf "$WORKDIR"' EXIT
curl -fsSL "$VERSION_URL" -o "$WORKDIR/version.json"
IMAGE="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["container"]["image"])' "$WORKDIR/version.json")"
DIGEST="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["container"]["digest"])' "$WORKDIR/version.json")"
LABEL="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["label"])' "$WORKDIR/version.json")"

echo "Pulling $IMAGE"
if docker image inspect "$IMAGE" >/dev/null 2>&1; then
  echo "Using the local image $IMAGE."
else
  docker pull "$IMAGE"
fi
PULLED="$(docker inspect --format='{{index .RepoDigests 0}}' "$IMAGE" || true)"
case "$PULLED" in
  *"$DIGEST"*) echo "Digest matches version.json." ;;
  *)
    if [ -n "$DIGEST" ]; then
      echo "The pulled image digest does not match version.json ($PULLED vs $DIGEST)."
      exit 1
    fi
    ;;
esac

BLUE_NAME="${PROJECT}-blue"
GREEN_NAME="${PROJECT}-green"
LIVE_NAME=""
if running "$GREEN_NAME"; then
  LIVE_NAME="$GREEN_NAME"
elif running "$BLUE_NAME"; then
  LIVE_NAME="$BLUE_NAME"
elif running HotelDruid-api; then
  LIVE_NAME=HotelDruid-api
elif running api; then
  LIVE_NAME=api
fi

INCOMING_NAME="$GREEN_NAME"
if [ "$LIVE_NAME" = "$GREEN_NAME" ]; then
  INCOMING_NAME="$BLUE_NAME"
fi

PREVIOUS_UPSTREAM=""
if [ -f "$NGINX_CONF" ]; then
  PREVIOUS_UPSTREAM="$(current_upstream)"
fi

echo "Starting $INCOMING_NAME in standby"
if exists "$INCOMING_NAME" && [ "$INCOMING_NAME" != "$LIVE_NAME" ]; then
  docker rm -f "$INCOMING_NAME" >/dev/null 2>&1 || true
fi
NETWORK=""
if running HotelDruid-proxy; then
  NETWORK="$(shared_network HotelDruid-proxy "${LIVE_NAME:-}")"
elif [ -n "$LIVE_NAME" ]; then
  NETWORK="$(shared_network "$LIVE_NAME" "$LIVE_NAME")"
fi
NETWORK_ARGS=""
if [ -n "$NETWORK" ]; then
  NETWORK_ARGS="--network $NETWORK"
fi
# shellcheck disable=SC2086
docker run -d --name "$INCOMING_NAME" $NETWORK_ARGS \
  -e HOTELDRUID_STANDBY=true \
  -e HOTELDRUID_DATAROOT=/data \
  -e ASPNETCORE_URLS=http://+:8080 \
  -v "$DATA:/data" \
  "$IMAGE"

echo "Waiting for $INCOMING_NAME health"
ok=0
i=0
while [ "$i" -lt 40 ]; do
  if docker exec "$INCOMING_NAME" curl -fsS http://127.0.0.1:8080/health >/dev/null 2>&1; then
    BUILD="$(docker exec "$INCOMING_NAME" curl -fsS http://127.0.0.1:8080/api/status || true)"
    REPORTED="$(printf '%s' "$BUILD" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("BuildNumber") or "")')"
    [ "$REPORTED" = "$LABEL" ] && ok=1 && break
  fi
  i=$((i + 1))
  sleep 1
done
if [ "$ok" -ne 1 ]; then
  echo "$INCOMING_NAME failed its smoke test."
  remove_incoming
  exit 1
fi

if running HotelDruid-proxy; then
  echo "Pointing nginx at $INCOMING_NAME"
  if ! point_proxy "$INCOMING_NAME"; then
    echo "nginx could not be pointed at $INCOMING_NAME."
    restore_proxy
    remove_incoming
    exit 1
  fi
  sleep 1
  if ! proxy_healthy; then
    echo "Proxy smoke test failed. Rolling back to ${PREVIOUS_UPSTREAM:-the previous container}."
    restore_proxy
    remove_incoming
    exit 1
  fi
fi

echo "Stopping ${LIVE_NAME:-the previous container}"
if [ -n "$LIVE_NAME" ] && running "$LIVE_NAME"; then
  docker stop "$LIVE_NAME"
fi

echo "Activating $INCOMING_NAME"
if ! docker exec "$INCOMING_NAME" curl -fsS -X POST http://127.0.0.1:8080/api/system/activate >/dev/null; then
  echo "Activate failed. Rolling back to ${LIVE_NAME:-the previous container}."
  if [ -n "$LIVE_NAME" ]; then
    docker start "$LIVE_NAME" >/dev/null 2>&1 || true
  fi
  if running HotelDruid-proxy; then
    restore_proxy
  fi
  docker stop "$INCOMING_NAME" >/dev/null 2>&1 || true
  exit 1
fi

echo "$INCOMING_NAME $LABEL is serving."

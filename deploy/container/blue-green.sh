#!/bin/sh
# Blue-green update for the hotel container behind nginx.
# Green starts in standby, blue turns off, green leaves standby, nginx points at green.
set -eu

ROOT="$(CDPATH= cd -- "$(dirname "$0")" && pwd)"
COMPOSE_DIR="$ROOT/compose"
VERSION_URL="${HOTELDRUID_VERSION_URL:-https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest/version.json}"
PROJECT="${COMPOSE_PROJECT_NAME:-hoteldruid}"
DATA="${HOTELDRUID_DATA:-hoteldruid_data}"

need() { command -v "$1" >/dev/null 2>&1 || { echo "$1 is required."; exit 1; }; }
need docker
need curl
need python3

running() { docker ps --format '{{.Names}}' | grep -qx "$1"; }
exists() { docker ps -a --format '{{.Names}}' | grep -qx "$1"; }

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

echo "Starting $INCOMING_NAME in standby"
if exists "$INCOMING_NAME" && [ "$INCOMING_NAME" != "$LIVE_NAME" ]; then
  docker rm -f "$INCOMING_NAME" >/dev/null 2>&1 || true
fi
NETWORK=""
if running HotelDruid-proxy; then
  NETWORK="$(docker inspect HotelDruid-proxy --format '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{end}}')"
elif [ -n "$LIVE_NAME" ]; then
  NETWORK="$(docker inspect "$LIVE_NAME" --format '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{end}}')"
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
  docker rm -f "$INCOMING_NAME" >/dev/null 2>&1 || true
  exit 1
fi

echo "Stopping ${LIVE_NAME:-the previous container}"
if [ -n "$LIVE_NAME" ] && running "$LIVE_NAME"; then
  docker stop "$LIVE_NAME"
fi

echo "Activating $INCOMING_NAME"
docker exec "$INCOMING_NAME" curl -fsS -X POST http://127.0.0.1:8080/api/system/activate >/dev/null

if running HotelDruid-proxy; then
  echo "Pointing nginx at $INCOMING_NAME"
  docker exec HotelDruid-proxy sh -c "sed -i -E 's/(api|HotelDruid-api|hoteldruid-blue|hoteldruid-green|${PROJECT}-blue|${PROJECT}-green):8080/${INCOMING_NAME}:8080/' /etc/nginx/conf.d/default.conf && nginx -s reload" || true
  sleep 1
  if ! curl -kfsS https://127.0.0.1/health >/dev/null 2>&1 && ! curl -fsS http://127.0.0.1/health >/dev/null 2>&1; then
    echo "Proxy smoke test failed. Rolling back to ${LIVE_NAME:-the previous container}."
    if [ -n "$LIVE_NAME" ]; then
      docker exec HotelDruid-proxy sh -c "sed -i -E 's/${INCOMING_NAME}:8080/${LIVE_NAME}:8080/' /etc/nginx/conf.d/default.conf && nginx -s reload" || true
      docker start "$LIVE_NAME" >/dev/null 2>&1 || true
    fi
    docker stop "$INCOMING_NAME" >/dev/null 2>&1 || true
    exit 1
  fi
fi

echo "$INCOMING_NAME $LABEL is serving."

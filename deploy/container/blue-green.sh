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

WORKDIR="$(mktemp -d)"
trap 'rm -rf "$WORKDIR"' EXIT
curl -fsSL "$VERSION_URL" -o "$WORKDIR/version.json"
IMAGE="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["container"]["image"])' "$WORKDIR/version.json")"
DIGEST="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["container"]["digest"])' "$WORKDIR/version.json")"
LABEL="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["label"])' "$WORKDIR/version.json")"

echo "Pulling $IMAGE"
docker pull "$IMAGE"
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
if ! docker ps --format '{{.Names}}' | grep -qx "$BLUE_NAME"; then
  if docker ps --format '{{.Names}}' | grep -qx HotelDruid-api; then
    BLUE_NAME=HotelDruid-api
  fi
fi

echo "Starting green in standby"
docker rm -f "$GREEN_NAME" >/dev/null 2>&1 || true
NETWORK=""
if docker ps --format '{{.Names}}' | grep -qx HotelDruid-proxy; then
  NETWORK="$(docker inspect HotelDruid-proxy --format '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{end}}')"
elif docker ps --format '{{.Names}}' | grep -qx "$BLUE_NAME"; then
  NETWORK="$(docker inspect "$BLUE_NAME" --format '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{end}}')"
fi
NETWORK_ARGS=""
if [ -n "$NETWORK" ]; then
  NETWORK_ARGS="--network $NETWORK"
fi
# shellcheck disable=SC2086
docker run -d --name "$GREEN_NAME" $NETWORK_ARGS \
  -e HOTELDRUID_STANDBY=true \
  -e HOTELDRUID_DATAROOT=/data \
  -e ASPNETCORE_URLS=http://+:8080 \
  -v "$DATA:/data" \
  "$IMAGE"

echo "Waiting for green health"
ok=0
i=0
while [ "$i" -lt 40 ]; do
  if docker exec "$GREEN_NAME" curl -fsS http://127.0.0.1:8080/health >/dev/null 2>&1; then
    BUILD="$(docker exec "$GREEN_NAME" curl -fsS http://127.0.0.1:8080/api/status || true)"
    REPORTED="$(printf '%s' "$BUILD" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("BuildNumber") or "")')"
    [ "$REPORTED" = "$LABEL" ] && ok=1 && break
  fi
  i=$((i + 1))
  sleep 1
done
if [ "$ok" -ne 1 ]; then
  echo "Green failed its smoke test."
  docker rm -f "$GREEN_NAME" >/dev/null 2>&1 || true
  exit 1
fi

echo "Stopping blue"
if docker ps --format '{{.Names}}' | grep -qx "$BLUE_NAME"; then
  docker stop "$BLUE_NAME"
fi

echo "Activating green"
docker exec "$GREEN_NAME" curl -fsS -X POST http://127.0.0.1:8080/api/system/activate >/dev/null

NGINX_CONF="$COMPOSE_DIR/nginx/default.conf"
if docker ps --format '{{.Names}}' | grep -qx HotelDruid-proxy; then
  echo "Pointing nginx at green"
  docker exec HotelDruid-proxy sh -c "sed -i 's/api:8080/${GREEN_NAME}:8080/; s/${BLUE_NAME}:8080/${GREEN_NAME}:8080/' /etc/nginx/conf.d/default.conf && nginx -s reload" || true
  sleep 1
  if ! curl -kfsS https://127.0.0.1/health >/dev/null 2>&1 && ! curl -fsS http://127.0.0.1/health >/dev/null 2>&1; then
    echo "Proxy smoke test failed. Rolling back to blue."
    docker exec HotelDruid-proxy sh -c "sed -i 's/${GREEN_NAME}:8080/api:8080/' /etc/nginx/conf.d/default.conf && nginx -s reload" || true
    docker stop "$GREEN_NAME" >/dev/null 2>&1 || true
    docker start "$BLUE_NAME" >/dev/null 2>&1 || true
    exit 1
  fi
fi

echo "Green $LABEL is serving."

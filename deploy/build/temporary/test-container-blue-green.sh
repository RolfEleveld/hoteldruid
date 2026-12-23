#!/bin/sh
# Temporary container blue-green test for pull requests. Remove after it passes cleanly.
set -eu

ROOT="$(CDPATH= cd -- "$(dirname "$0")/../../.." && pwd)"
COMPOSE_DIR="$ROOT/deploy/container/compose"
WORK="${RUNNER_TEMP:-/tmp}/hoteldruid-blue-green"
DATA="$WORK/data"
CERTS="$WORK/certs"
BLUE_BUILD=510
GREEN_BUILD=511
FAILED=0

cleanup() {
  status=$?
  if [ "$status" -ne 0 ] || [ "$FAILED" -ne 0 ]; then
    echo "---- container logs ----"
    docker ps -a || true
    for name in HotelDruid-api hoteldruid-blue hoteldruid-green HotelDruid-proxy; do
      echo "LOGS $name"
      docker logs "$name" 2>&1 | tail -n 80 || true
    done
    echo "---- nginx ----"
    docker exec HotelDruid-proxy cat /etc/nginx/conf.d/default.conf 2>/dev/null || true
  fi
  docker rm -f hoteldruid-green hoteldruid-blue HotelDruid-api HotelDruid-proxy >/dev/null 2>&1 || true
  docker compose -f "$COMPOSE_DIR/plain.yml" -f "$COMPOSE_DIR/proxy.yml" -f "$COMPOSE_DIR/blue-green.yml" down -v >/dev/null 2>&1 || true
  docker run --rm -v "$WORK:/cleanup" alpine:3.20 rm -rf /cleanup/data >/dev/null 2>&1 || true
  rm -rf "$WORK" || true
  exit "$status"
}
trap cleanup EXIT

need() { command -v "$1" >/dev/null 2>&1 || { echo "$1 is required."; exit 1; }; }
need docker
need curl
need python3
need openssl

mkdir -p "$DATA" "$CERTS" "$WORK/serve"
openssl req -x509 -newkey rsa:2048 -sha256 -days 1 -nodes \
  -subj "/CN=localhost" \
  -keyout "$CERTS/privkey.pem" \
  -out "$CERTS/fullchain.pem" >/dev/null 2>&1

echo "Building blue image 4.10.9.$BLUE_BUILD"
docker build -f "$ROOT/deploy/container/Dockerfile" \
  --build-arg HOTELDRUID_BUILD_NUMBER="$BLUE_BUILD" \
  -t hoteldruid:blue \
  -t hoteldruid:local \
  "$ROOT"

echo "Building green image 4.10.9.$GREEN_BUILD"
docker build -f "$ROOT/deploy/container/Dockerfile" \
  --build-arg HOTELDRUID_BUILD_NUMBER="$GREEN_BUILD" \
  -t hoteldruid:green \
  "$ROOT"

echo "Building a failing image"
printf 'FROM alpine:3.20\nCMD ["sh","-c","echo failing image; exit 1"]\n' > "$WORK/Dockerfile.fail"
docker build -t hoteldruid:fail -f "$WORK/Dockerfile.fail" "$WORK"

export HOTELDRUID_IMAGE=hoteldruid:blue
export HOTELDRUID_DATA="$DATA"
export TLS_CERT_PATH="$CERTS/fullchain.pem"
export TLS_KEY_PATH="$CERTS/privkey.pem"
export COMPOSE_PROJECT_NAME=hoteldruid

docker compose -f "$COMPOSE_DIR/plain.yml" -f "$COMPOSE_DIR/proxy.yml" -f "$COMPOSE_DIR/blue-green.yml" up -d

echo "Waiting for nginx to serve blue"
ok=0
i=0
while [ "$i" -lt 40 ]; do
  if curl -kfsS https://127.0.0.1/api/status >/dev/null 2>&1; then
    ok=1
    break
  fi
  i=$((i + 1))
  sleep 2
done
[ "$ok" -eq 1 ] || { echo "nginx did not serve the blue hotel."; exit 1; }
BLUE_STATUS="$(curl -kfsS https://127.0.0.1/api/status)"
echo "$BLUE_STATUS" | grep -q "4.10.9.$BLUE_BUILD" || { echo "Blue status was $BLUE_STATUS"; exit 1; }

echo "Confirm a standby green is healthy and read-only"
NETWORK="$(docker inspect HotelDruid-proxy --format '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{end}}')"
docker rm -f hoteldruid-green >/dev/null 2>&1 || true
docker run -d --name hoteldruid-green --network "$NETWORK" \
  -e HOTELDRUID_STANDBY=true \
  -e HOTELDRUID_DATAROOT=/data \
  -e ASPNETCORE_URLS=http://+:8080 \
  -v "$DATA:/data" \
  hoteldruid:green
ok=0
i=0
while [ "$i" -lt 40 ]; do
  if docker exec hoteldruid-green curl -fsS http://127.0.0.1:8080/health >/dev/null 2>&1; then
    ok=1
    break
  fi
  i=$((i + 1))
  sleep 1
done
[ "$ok" -eq 1 ] || { echo "Standby green did not become healthy."; exit 1; }
STANDBY="$(docker exec hoteldruid-green curl -fsS http://127.0.0.1:8080/api/status)"
echo "$STANDBY" | grep -q '"standby":true\|"Standby":true' || { echo "Green was not in standby: $STANDBY"; exit 1; }
WRITE_CODE="$(docker exec hoteldruid-green curl -s -o /dev/null -w '%{http_code}' -X PUT http://127.0.0.1:8080/api/system/configuration -H 'Content-Type: application/json' -d '{"Id":"system"}')"
[ "$WRITE_CODE" = "503" ] || { echo "Standby green accepted a write with HTTP $WRITE_CODE."; exit 1; }
docker rm -f hoteldruid-green >/dev/null

cat > "$WORK/serve/version.json" <<EOF
{"version":"4.10.9","build":$GREEN_BUILD,"label":"4.10.9.$GREEN_BUILD","commit":"temporary","publishedUtc":"2026-12-23T00:00:00Z","packages":{},"container":{"image":"hoteldruid:green","digest":""}}
EOF

python3 -m http.server 18081 --directory "$WORK/serve" >/tmp/hoteldruid-version-server.log 2>&1 &
SERVER_PID=$!
sleep 1

echo "Running blue-green.sh"
HOTELDRUID_VERSION_URL="http://127.0.0.1:18081/version.json" \
  HOTELDRUID_DATA="$DATA" \
  COMPOSE_PROJECT_NAME=hoteldruid \
  sh "$ROOT/deploy/container/blue-green.sh"

GREEN_STATUS="$(curl -kfsS https://127.0.0.1/api/status)"
echo "$GREEN_STATUS" | grep -q "4.10.9.$GREEN_BUILD" || { echo "nginx did not serve green: $GREEN_STATUS"; exit 1; }
grep -q 'proxy_pass http://hoteldruid-green:8080;' "$COMPOSE_DIR/nginx/default.conf" || { echo "The host nginx config was not updated."; exit 1; }
if docker ps --format '{{.Names}}' | grep -qx hoteldruid-blue || docker ps --format '{{.Names}}' | grep -qx HotelDruid-api; then
  echo "The old container is still running after the switch."
  exit 1
fi
STANDBY_AFTER="$(curl -kfsS https://127.0.0.1/api/status)"
echo "$STANDBY_AFTER" | grep -q '"standby":false\|"Standby":false' || { echo "Green is still in standby: $STANDBY_AFTER"; exit 1; }

echo "Running a failing update"
cat > "$WORK/serve/version.json" <<EOF
{"version":"4.10.9","build":512,"label":"4.10.9.512","commit":"temporary-fail","publishedUtc":"2026-12-23T00:00:00Z","packages":{},"container":{"image":"hoteldruid:fail","digest":""}}
EOF
if HOTELDRUID_VERSION_URL="http://127.0.0.1:18081/version.json" \
  HOTELDRUID_DATA="$DATA" \
  COMPOSE_PROJECT_NAME=hoteldruid \
  sh "$ROOT/deploy/container/blue-green.sh"; then
  echo "The failing update succeeded unexpectedly."
  exit 1
fi
AFTER_FAIL="$(curl -kfsS https://127.0.0.1/api/status)"
echo "$AFTER_FAIL" | grep -q "4.10.9.$GREEN_BUILD" || { echo "nginx did not keep the previous build: $AFTER_FAIL"; exit 1; }
grep -q 'proxy_pass http://hoteldruid-green:8080;' "$COMPOSE_DIR/nginx/default.conf" || { echo "The failed update changed the host nginx config."; exit 1; }

kill "$SERVER_PID" >/dev/null 2>&1 || true
echo "Container blue-green test passed."

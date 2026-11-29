#!/usr/bin/env bash
# Open Hotel Belvedere on a public HTTPS address for a short review, then remove it.
# Run from an Azure Pipelines agent that is already signed in with AzureCLI@2.
# The customer opens the address printed in the log. The build agent itself is not that address.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
cd "$ROOT"

value_or() {
  if [[ -z "${1:-}" || "$1" == \$\(* ]]; then
    printf '%s' "$2"
  else
    printf '%s' "$1"
  fi
}

RG="$(value_or "${HOTELDRUID_DEMO_RG:-}" "")"
ACR="$(value_or "${HOTELDRUID_DEMO_ACR:-}" "")"
ENV_NAME="$(value_or "${HOTELDRUID_DEMO_ENVIRONMENT:-}" "hoteldruid-demo")"
LOCATION="$(value_or "${HOTELDRUID_DEMO_LOCATION:-}" "westeurope")"
IMAGE="$(value_or "${HOTELDRUID_IMAGE:-}" "ghcr.io/rolfeleveld/hoteldruid:blazor")"
HOLD="$(value_or "${HOLD_MINUTES:-}" "10")"
GHCR_TOKEN="$(value_or "${GHCR_TOKEN:-}" "")"
GHCR_USER="$(value_or "${GHCR_USER:-}" "rolfeleveld")"
BUILD_ID="${BUILD_BUILDID:-$(date -u +%Y%m%d%H%M%S)}"
APP_NAME="hd${BUILD_ID}"
APP_NAME="$(printf '%s' "$APP_NAME" | tr '[:upper:]' '[:lower:]' | tr -cd 'a-z0-9-' | cut -c1-32)"
EXPORT_DIR="${BUILD_ARTIFACTSTAGINGDIRECTORY:-$ROOT/artifacts}/belvedere"
mkdir -p "$EXPORT_DIR"

if [[ -z "$RG" || -z "$ACR" ]]; then
  echo "Set HOTELDRUID_DEMO_RG and HOTELDRUID_DEMO_ACR. Those are the Azure resource group and the container registry for this demo."
  exit 1
fi

cleanup() {
  if [[ -n "${APP_NAME:-}" ]]; then
    az containerapp delete --name "$APP_NAME" --resource-group "$RG" --yes >/dev/null 2>&1 || true
  fi
  rm -rf "$ROOT/deploy/lab/scenario-out"
}
trap cleanup EXIT

echo "Preparing the lab in $RG ($LOCATION)."
az group create --name "$RG" --location "$LOCATION" --output none
if ! az acr show --name "$ACR" --resource-group "$RG" --output none >/dev/null 2>&1; then
  az acr create --name "$ACR" --resource-group "$RG" --location "$LOCATION" --sku Basic --admin-enabled true --output none
fi
if ! az containerapp env show --name "$ENV_NAME" --resource-group "$RG" --output none >/dev/null 2>&1; then
  echo "Creating the Container Apps environment. The first run takes several minutes. Later runs reuse it."
  az containerapp env create --name "$ENV_NAME" --resource-group "$RG" --location "$LOCATION" --logs-destination none --output none
fi

if [[ -n "$GHCR_TOKEN" ]]; then
  echo "$GHCR_TOKEN" | docker login ghcr.io --username "$GHCR_USER" --password-stdin
fi
echo "Pulling $IMAGE"
docker pull "$IMAGE"

START="$(date -u -d '5 years ago' +%F)"
END="$(date -u -d '6 months' +%F)"
echo "Writing Hotel Belvedere for $START through $END."
docker run --rm -v "$ROOT:/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet publish tools/HotelDruid.Scenario/HotelDruid.Scenario.csproj \
    -c Release -r linux-musl-x64 --self-contained true -o /src/deploy/lab/scenario-out

DEMO_IMAGE="${ACR}.azurecr.io/hoteldruid-demo:${BUILD_ID}"
docker build -f deploy/lab/Dockerfile \
  --build-arg "HOTELDRUID_IMAGE=${IMAGE}" \
  --build-arg "START=${START}" \
  --build-arg "END=${END}" \
  -t "$DEMO_IMAGE" \
  deploy/lab

az acr login --name "$ACR"
docker push "$DEMO_IMAGE"

ACR_USER="$(az acr credential show --name "$ACR" --query username --output tsv)"
ACR_PASS="$(az acr credential show --name "$ACR" --query "passwords[0].value" --output tsv)"
if [[ -z "$ACR_USER" || -z "$ACR_PASS" ]]; then
  echo "The registry $ACR has no admin credential. Enable it once with: az acr update --name $ACR --admin-enabled true"
  exit 1
fi

echo "Starting the desk."
az containerapp create \
  --name "$APP_NAME" \
  --resource-group "$RG" \
  --environment "$ENV_NAME" \
  --image "$DEMO_IMAGE" \
  --registry-server "${ACR}.azurecr.io" \
  --registry-username "$ACR_USER" \
  --registry-password "$ACR_PASS" \
  --ingress external \
  --target-port 8080 \
  --cpu 1.0 \
  --memory 2.0Gi \
  --min-replicas 1 \
  --max-replicas 1 \
  --output none

FQDN="$(az containerapp show --name "$APP_NAME" --resource-group "$RG" --query properties.configuration.ingress.fqdn --output tsv)"
DEMO_URL="https://${FQDN}"
printf '%s\n' "$DEMO_URL" > "$EXPORT_DIR/demo-url.txt"

echo "##[section]Hotel Belvedere is starting at ${DEMO_URL}"
ready=0
for _ in $(seq 1 60); do
  code="$(curl -fsS -o /dev/null -w '%{http_code}' --max-time 15 "${DEMO_URL}/health" || true)"
  if [[ "$code" == "200" ]]; then
    ready=1
    break
  fi
  sleep 5
done
if [[ "$ready" != "1" ]]; then
  echo "The public address did not answer at ${DEMO_URL}/health"
  exit 1
fi

if command -v pwsh >/dev/null 2>&1; then
  pwsh -NoProfile -File deploy/build/scenario-test.ps1 -BaseUrl "$DEMO_URL"
else
  curl -fsS --max-time 30 "$DEMO_URL/" | grep -q 'id="app"'
  echo "Health and the desk page answered. PowerShell was not on this agent, so the full smoke script was skipped."
fi

echo "##[section]Open this address. It closes in ${HOLD} minutes."
echo "DEMO_URL=${DEMO_URL}"
sleep "$((HOLD * 60))"

echo "Exporting the hotel."
curl -fsS --max-time 300 -X POST -H 'Content-Type: application/json' -d '{}' \
  "${DEMO_URL}/api/export/create" -o "$EXPORT_DIR/create.json"
EXPORT_ID="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["exportId"])' "$EXPORT_DIR/create.json")"
status="processing"
deadline="$((SECONDS + 300))"
while [[ "$status" != "completed" && "$status" != "failed" && "$SECONDS" -lt "$deadline" ]]; do
  sleep 2
  curl -fsS --max-time 30 "${DEMO_URL}/api/export/${EXPORT_ID}/status" -o "$EXPORT_DIR/status.json"
  status="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["status"])' "$EXPORT_DIR/status.json")"
done
if [[ "$status" != "completed" ]]; then
  echo "Export status was ${status}."
  exit 1
fi
curl -fsS --max-time 300 "${DEMO_URL}/api/export/${EXPORT_ID}/download" -o "$EXPORT_DIR/hoteldruid-belvedere.zip"
echo "Saved $EXPORT_DIR/hoteldruid-belvedere.zip"
echo "Removing ${DEMO_URL}"

#!/bin/sh
# Install HotelDruid and the Manager on Linux.
#   curl -fsSL https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest/install.sh | sh
set -eu

REPOSITORY="${HOTELDRUID_REPOSITORY:-RolfEleveld/hoteldruid}"
PROGRAM_ROOT="${HOTELDRUID_PROGRAM_ROOT:-/opt/hoteldruid}"
DATA_ROOT="${HOTELDRUID_DATA_ROOT:-/var/lib/hoteldruid}"
HTTP_PORT="${HOTELDRUID_HTTP_PORT:-5000}"
HOUSE_NAME="${HOTELDRUID_HOUSE:-desk}"
VERSION_URL="${HOTELDRUID_VERSION_URL:-https://github.com/$REPOSITORY/releases/download/blazor-latest/version.json}"
PACKAGE_BASE="${HOTELDRUID_PACKAGE_BASE:-https://github.com/$REPOSITORY/releases/download/blazor-latest}"

need() {
  command -v "$1" >/dev/null 2>&1 || { echo "$1 is required."; exit 1; }
}

need curl
need sha256sum
need unzip
need python3

if [ "$(id -u)" -ne 0 ]; then
  PROGRAM_ROOT="${HOTELDRUID_PROGRAM_ROOT:-$HOME/.hoteldruid/opt}"
  DATA_ROOT="${HOTELDRUID_DATA_ROOT:-$HOME/.hoteldruid/var}"
fi

WORKDIR="$(mktemp -d)"
trap 'rm -rf "$WORKDIR"' EXIT

echo "Reading $VERSION_URL"
curl -fsSL "$VERSION_URL" -o "$WORKDIR/version.json"
LABEL="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["label"])' "$WORKDIR/version.json")"
BUILD="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["build"])' "$WORKDIR/version.json")"
FILE="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["packages"]["linux-x64"]["file"])' "$WORKDIR/version.json")"
HASH="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["packages"]["linux-x64"]["sha256"])' "$WORKDIR/version.json")"

echo "Downloading $FILE"
curl -fsSL "$PACKAGE_BASE/$FILE" -o "$WORKDIR/$FILE"
echo "$HASH  $WORKDIR/$FILE" | sha256sum -c -

mkdir -p "$PROGRAM_ROOT/versions/$LABEL" "$PROGRAM_ROOT/manager" "$DATA_ROOT/manager" "$DATA_ROOT/houses/$HOUSE_NAME/data" "$DATA_ROOT/downloads" "$DATA_ROOT/backups"
unzip -q "$WORKDIR/$FILE" -d "$PROGRAM_ROOT/versions/$LABEL"
chmod +x "$PROGRAM_ROOT/versions/$LABEL/HotelDruid.Api" || true

if [ -f "$PROGRAM_ROOT/versions/$LABEL/HotelDruid.Manager" ]; then
  cp "$PROGRAM_ROOT/versions/$LABEL/HotelDruid.Manager" "$PROGRAM_ROOT/manager/HotelDruid.Manager"
  chmod +x "$PROGRAM_ROOT/manager/HotelDruid.Manager"
elif [ -f "$PROGRAM_ROOT/versions/$LABEL/HotelDruid.Manager.dll" ]; then
  cp "$PROGRAM_ROOT/versions/$LABEL/HotelDruid.Manager.dll" "$PROGRAM_ROOT/manager/"
fi

CERT_DIR="$DATA_ROOT/certs"
if [ ! -f "$CERT_DIR/desk.pfx" ] && [ ! -f "$CERT_DIR/desk.crt" ]; then
  if [ -f "$PROGRAM_ROOT/versions/$LABEL/desk-certificate.sh" ]; then
    HOTELDRUID_CERT_DIR="$CERT_DIR" sh "$PROGRAM_ROOT/versions/$LABEL/desk-certificate.sh"
  elif [ -f "$(dirname "$0")/desk-certificate.sh" ]; then
    HOTELDRUID_CERT_DIR="$CERT_DIR" sh "$(dirname "$0")/desk-certificate.sh"
  fi
fi

python3 - "$DATA_ROOT/manager/manager.json" "$HOUSE_NAME" "$HTTP_PORT" "$DATA_ROOT/houses/$HOUSE_NAME/data" "$LABEL" "$BUILD" "$CERT_DIR" "$VERSION_URL" "$PACKAGE_BASE" <<'PY'
import json, os, sys
path, name, port, data, label, build, cert_dir, version_url, package_base = sys.argv[1:]
document = {
  "houseMode": "independent",
  "autoUpdate": False,
  "checkKind": "daily",
  "checkAt": "03:00",
  "checkIntervalHours": 24,
  "versionUrl": version_url,
  "packageBaseUrl": package_base,
  "certificatePath": os.path.join(cert_dir, "desk.pfx") if os.path.exists(os.path.join(cert_dir, "desk.pfx")) else os.path.join(cert_dir, "desk.crt"),
  "certificateKeyPath": os.path.join(cert_dir, "desk.key") if os.path.exists(os.path.join(cert_dir, "desk.key")) else None,
  "houses": [{
    "name": name,
    "httpPort": int(port),
    "httpsPort": int(port) + 1 if os.path.exists(os.path.join(cert_dir, "desk.pfx")) or os.path.exists(os.path.join(cert_dir, "desk.crt")) else 0,
    "dataFolder": data,
    "installedLabel": label,
    "installedBuild": int(build),
    "state": "idle"
  }]
}
os.makedirs(os.path.dirname(path), exist_ok=True)
with open(path, "w", encoding="utf-8") as handle:
    json.dump(document, handle, indent=2)
PY

MANAGER="$PROGRAM_ROOT/manager/HotelDruid.Manager"
if [ ! -x "$MANAGER" ] && [ -f "$PROGRAM_ROOT/manager/HotelDruid.Manager.dll" ]; then
  MANAGER="dotnet $PROGRAM_ROOT/manager/HotelDruid.Manager.dll"
fi

if [ "$(id -u)" -eq 0 ] && command -v systemctl >/dev/null 2>&1; then
  cat > /etc/systemd/system/hoteldruid-manager.service <<EOF
[Unit]
Description=HotelDruid Manager check and deploy
After=network-online.target

[Service]
Type=oneshot
Environment=HOTELDRUID_MANAGER_ROOT=$DATA_ROOT
ExecStart=$MANAGER tick --root $DATA_ROOT
EOF
  cat > /etc/systemd/system/hoteldruid-manager.timer <<EOF
[Unit]
Description=HotelDruid Manager daily check

[Timer]
OnCalendar=*-*-* 03:00:00
Persistent=true
OnBootSec=2min

[Install]
WantedBy=timers.target
EOF
  cat > /etc/systemd/system/hoteldruid-desk.service <<EOF
[Unit]
Description=HotelDruid desk
After=network-online.target

[Service]
Type=simple
Environment=HOTELDRUID_MANAGER_ROOT=$DATA_ROOT
Environment=HOTELDRUID_PROGRAM_ROOT=$PROGRAM_ROOT
ExecStart=/bin/sh $PROGRAM_ROOT/start-installed.sh $HOUSE_NAME
Restart=always
RestartSec=2

[Install]
WantedBy=multi-user.target
EOF
  cp "$(dirname "$0")/start-installed.sh" "$PROGRAM_ROOT/start-installed.sh" 2>/dev/null || true
  if [ -f "$PROGRAM_ROOT/versions/$LABEL/start-installed.sh" ]; then
    cp "$PROGRAM_ROOT/versions/$LABEL/start-installed.sh" "$PROGRAM_ROOT/start-installed.sh"
  fi
  chmod +x "$PROGRAM_ROOT/start-installed.sh" || true
  systemctl daemon-reload
  systemctl enable --now hoteldruid-manager.timer
  systemctl enable --now hoteldruid-desk.service
elif command -v crontab >/dev/null 2>&1; then
  (crontab -l 2>/dev/null | grep -v hoteldruid-manager; echo "0 3 * * * HOTELDRUID_MANAGER_ROOT=$DATA_ROOT $MANAGER tick --root $DATA_ROOT") | crontab -
fi

if [ "$(id -u)" -eq 0 ] && command -v systemctl >/dev/null 2>&1 && [ -f /etc/systemd/system/hoteldruid-desk.service ]; then
  systemctl restart hoteldruid-desk.service || true
else
  HOTELDRUID_MANAGER_ROOT="$DATA_ROOT" $MANAGER start-house "$HOUSE_NAME" --root "$DATA_ROOT" || true
fi
echo "HotelDruid $LABEL is installed. Data is in $DATA_ROOT."
echo "Existing copy-folder hotels stay where they are. Add each one once on /setup."

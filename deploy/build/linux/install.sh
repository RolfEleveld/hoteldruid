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

# manager.json, versions, and the Manager binary all live under DATA_ROOT.
mkdir -p "$DATA_ROOT/versions/$LABEL" "$DATA_ROOT/manager" "$DATA_ROOT/houses/$HOUSE_NAME/data" "$DATA_ROOT/downloads" "$DATA_ROOT/backups" "$PROGRAM_ROOT"
unzip -q "$WORKDIR/$FILE" -d "$DATA_ROOT/versions/$LABEL"
chmod +x "$DATA_ROOT/versions/$LABEL/HotelDruid.Api" || true

if [ -d "$DATA_ROOT/versions/$LABEL/channels" ]; then
  mkdir -p "$DATA_ROOT/channels"
  cp -R "$DATA_ROOT/versions/$LABEL/channels/." "$DATA_ROOT/channels/"
  chmod +x "$DATA_ROOT/channels/HotelDruid.Channels.Agent" || true
  chmod +x "$DATA_ROOT/channels/HotelDruid.Channels.Website" || true
fi

if [ -d "$DATA_ROOT/versions/$LABEL/manager" ]; then
  cp -R "$DATA_ROOT/versions/$LABEL/manager/." "$DATA_ROOT/manager/"
  chmod +x "$DATA_ROOT/manager/HotelDruid.Manager" || true
elif [ -f "$DATA_ROOT/versions/$LABEL/HotelDruid.Manager" ]; then
  cp "$DATA_ROOT/versions/$LABEL/HotelDruid.Manager" "$DATA_ROOT/manager/HotelDruid.Manager"
  chmod +x "$DATA_ROOT/manager/HotelDruid.Manager"
elif [ -f "$DATA_ROOT/versions/$LABEL/HotelDruid.Manager.dll" ]; then
  cp "$DATA_ROOT/versions/$LABEL/HotelDruid.Manager.dll" "$DATA_ROOT/manager/"
fi

if [ -f "$DATA_ROOT/versions/$LABEL/start-installed.sh" ]; then
  cp "$DATA_ROOT/versions/$LABEL/start-installed.sh" "$DATA_ROOT/start-installed.sh"
elif [ -f "$(dirname "$0")/start-installed.sh" ]; then
  cp "$(dirname "$0")/start-installed.sh" "$DATA_ROOT/start-installed.sh"
fi
chmod +x "$DATA_ROOT/start-installed.sh" || true

CERT_DIR="$DATA_ROOT/certs"
if [ ! -f "$CERT_DIR/desk.pfx" ] && [ ! -f "$CERT_DIR/desk.crt" ]; then
  if [ -f "$DATA_ROOT/versions/$LABEL/desk-certificate.sh" ]; then
    HOTELDRUID_CERT_DIR="$CERT_DIR" sh "$DATA_ROOT/versions/$LABEL/desk-certificate.sh"
  elif [ -f "$(dirname "$0")/desk-certificate.sh" ]; then
    HOTELDRUID_CERT_DIR="$CERT_DIR" sh "$(dirname "$0")/desk-certificate.sh"
  fi
fi

python3 - "$DATA_ROOT/manager/manager.json" "$HOUSE_NAME" "$HTTP_PORT" "$DATA_ROOT/houses/$HOUSE_NAME/data" "$LABEL" "$BUILD" "$CERT_DIR" "$VERSION_URL" "$PACKAGE_BASE" <<'PY'
import json, os, sys
path, name, port, data, label, build, cert_dir, version_url, package_base = sys.argv[1:]
pfx = os.path.join(cert_dir, "desk.pfx")
crt = os.path.join(cert_dir, "desk.crt")
key = os.path.join(cert_dir, "desk.key")
if os.path.exists(pfx):
    certificate_path = pfx
    certificate_key = None
elif os.path.exists(crt):
    certificate_path = crt
    certificate_key = key if os.path.exists(key) else None
else:
    certificate_path = None
    certificate_key = None
document = {
  "houseMode": "independent",
  "autoUpdate": False,
  "checkKind": "daily",
  "checkAt": "03:00",
  "checkIntervalHours": 24,
  "versionUrl": version_url,
  "packageBaseUrl": package_base,
  "certificatePath": certificate_path,
  "certificateKeyPath": certificate_key,
  "houses": [{
    "name": name,
    "httpPort": int(port),
    "httpsPort": int(port) + 1 if certificate_path else 0,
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

MANAGER="$DATA_ROOT/manager/HotelDruid.Manager"
if [ ! -x "$MANAGER" ] && [ -f "$DATA_ROOT/manager/HotelDruid.Manager.dll" ]; then
  MANAGER="dotnet $DATA_ROOT/manager/HotelDruid.Manager.dll"
fi

HOUSE_DATA="$DATA_ROOT/houses/$HOUSE_NAME/data"
AGENT="$DATA_ROOT/channels/HotelDruid.Channels.Agent"
if [ ! -x "$AGENT" ] && [ -f "$DATA_ROOT/channels/HotelDruid.Channels.Agent.dll" ]; then
  AGENT="dotnet $DATA_ROOT/channels/HotelDruid.Channels.Agent.dll"
fi
AGENT_URL="http://127.0.0.1:$HTTP_PORT"

if [ "$(id -u)" -eq 0 ] && command -v systemctl >/dev/null 2>&1; then
  cat > /etc/systemd/system/hoteldruid-manager.service <<EOF
[Unit]
Description=HotelDruid Manager check and deploy
After=network-online.target

[Service]
Type=oneshot
Environment=HOTELDRUID_MANAGER_ROOT=$DATA_ROOT
ExecStart=$MANAGER --root $DATA_ROOT tick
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
ExecStart=/bin/sh $DATA_ROOT/start-installed.sh $HOUSE_NAME
Restart=always
RestartSec=2

[Install]
WantedBy=multi-user.target
EOF
  cat > /etc/systemd/system/hoteldruid-channels.service <<EOF
[Unit]
Description=HotelDruid local channel agent
After=network-online.target hoteldruid-desk.service

[Service]
Type=oneshot
Environment=HOTELDRUID_DATAROOT=$HOUSE_DATA
ExecStart=$AGENT tick --data $HOUSE_DATA --url $AGENT_URL
EOF
  cat > /etc/systemd/system/hoteldruid-channels.timer <<EOF
[Unit]
Description=HotelDruid channel agent every five minutes

[Timer]
OnCalendar=*:0/5
Persistent=true
OnBootSec=2min

[Install]
WantedBy=timers.target
EOF
  systemctl daemon-reload
  systemctl enable --now hoteldruid-manager.timer
  systemctl enable --now hoteldruid-channels.timer
  systemctl enable --now hoteldruid-desk.service
elif command -v crontab >/dev/null 2>&1; then
  (crontab -l 2>/dev/null | grep -v hoteldruid-manager | grep -v hoteldruid-channels; echo "0 3 * * * HOTELDRUID_MANAGER_ROOT=$DATA_ROOT $MANAGER --root $DATA_ROOT tick"; echo "*/5 * * * * HOTELDRUID_DATAROOT=$HOUSE_DATA $AGENT tick --data $HOUSE_DATA --url $AGENT_URL") | crontab -
fi

if [ "$(id -u)" -eq 0 ] && command -v systemctl >/dev/null 2>&1 && [ -f /etc/systemd/system/hoteldruid-desk.service ]; then
  systemctl restart hoteldruid-desk.service || true
else
  HOTELDRUID_MANAGER_ROOT="$DATA_ROOT" $MANAGER --root "$DATA_ROOT" start-house "$HOUSE_NAME" || true
fi
echo "HotelDruid $LABEL is installed. Data is in $DATA_ROOT."
echo "Existing copy-folder hotels stay where they are. Add each one once on /setup."

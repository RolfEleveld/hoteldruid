#!/bin/sh
# Create a self-signed desk certificate for localhost and this machine name.
# The same certificate works on every port.
set -eu

ROOT="${HOTELDRUID_CERT_DIR:-/var/lib/hoteldruid/certs}"
DAYS="${HOTELDRUID_CERT_DAYS:-825}"
HOST_NAME="$(hostname 2>/dev/null || echo hoteldruid)"

if [ "$(id -u)" -eq 0 ]; then
  SERVICE_USER="${HOTELDRUID_USER:-hoteldruid}"
else
  SERVICE_USER="$(id -un)"
  ROOT="${HOTELDRUID_CERT_DIR:-$HOME/.hoteldruid/certs}"
fi

mkdir -p "$ROOT"
KEY="$ROOT/desk.key"
CRT="$ROOT/desk.crt"
PFX="$ROOT/desk.pfx"
PUB="$ROOT/desk.cer"

if [ -f "$CRT" ] && [ -f "$KEY" ]; then
  echo "The desk certificate is already at $CRT"
else
  openssl req -x509 -newkey rsa:2048 -sha256 -days "$DAYS" -nodes \
    -keyout "$KEY" -out "$CRT" \
    -subj "/CN=$HOST_NAME" \
    -addext "subjectAltName=DNS:localhost,DNS:$HOST_NAME,IP:127.0.0.1"
  openssl pkcs12 -export -inkey "$KEY" -in "$CRT" -out "$PFX" -passout pass:
  cp "$CRT" "$PUB"
  echo "Created $CRT"
fi

chmod 700 "$ROOT"
chmod 600 "$KEY" "$PFX"
chmod 644 "$CRT" "$PUB"
if [ "$(id -u)" -eq 0 ] && id "$SERVICE_USER" >/dev/null 2>&1; then
  chown -R "$SERVICE_USER:$SERVICE_USER" "$ROOT"
fi

echo "Public certificate: $PUB"
echo "Other computers trust that file. One certificate covers every port."
echo "PFX: $PFX"
echo "PEM certificate: $CRT"
echo "PEM key: $KEY"

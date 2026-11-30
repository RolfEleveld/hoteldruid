#!/bin/sh
# Nginx and Let's Encrypt for one container group.
# The hotel is 127.0.0.1:8080. Keycloak is 127.0.0.1:8081.
# Certificate files are copied onto the mounted share. Certbot's own
# directory stays on the container disk, because Azure Files breaks its symlinks.
set -eu

: "${APP_DOMAIN:?APP_DOMAIN is required}"
: "${AUTH_DOMAIN:?AUTH_DOMAIN is required}"
: "${CERTBOT_EMAIL:?CERTBOT_EMAIL is required}"

ADMIN_ALLOW_CIDR="${ADMIN_ALLOW_CIDR:-}"
WEBROOT=/var/www/certbot
CERT_DIR=/etc/nginx/certs
BACKUP=/cert-backup
LIVE="/etc/letsencrypt/live/${APP_DOMAIN}"

mkdir -p "$WEBROOT" "$CERT_DIR" "$BACKUP" /etc/letsencrypt

proxy_headers() {
  cat > /etc/nginx/proxy-headers.conf <<'EOF'
proxy_http_version 1.1;
proxy_set_header Host $host;
proxy_set_header X-Real-IP $remote_addr;
proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
proxy_set_header X-Forwarded-Proto $scheme;
proxy_set_header X-Forwarded-Host $host;
proxy_set_header X-Forwarded-Port $server_port;
proxy_read_timeout 300s;
client_max_body_size 32m;
EOF
}

admin_location() {
  case "$ADMIN_ALLOW_CIDR" in
    ""|0.0.0.0/0) return 0 ;;
  esac
  case "$ADMIN_ALLOW_CIDR" in
    *[!\.0-9a-fA-F:/]*)
      echo "ADMIN_ALLOW_CIDR is not an address. The Keycloak console is open."
      return 0
      ;;
  esac
  cat <<EOF
    location /admin/ {
        allow ${ADMIN_ALLOW_CIDR};
        deny all;
        proxy_pass http://127.0.0.1:8081;
        include /etc/nginx/proxy-headers.conf;
    }
EOF
}

write_http() {
  cat > /etc/nginx/conf.d/default.conf <<EOF
server {
    listen 80;
    server_name ${APP_DOMAIN} ${AUTH_DOMAIN};
    location /.well-known/acme-challenge/ { root ${WEBROOT}; }
    location / { return 200 'certificate pending\n'; add_header Content-Type text/plain; }
}
EOF
}

write_https() {
  admin="$(admin_location || true)"
  cat > /etc/nginx/conf.d/default.conf <<EOF
server {
    listen 80;
    server_name ${APP_DOMAIN} ${AUTH_DOMAIN};
    location /.well-known/acme-challenge/ { root ${WEBROOT}; }
    location / { return 301 https://\$host\$request_uri; }
}

server {
    listen 443 ssl;
    server_name ${APP_DOMAIN};
    ssl_certificate     ${CERT_DIR}/fullchain.pem;
    ssl_certificate_key ${CERT_DIR}/privkey.pem;
    location / {
        proxy_pass http://127.0.0.1:8080;
        include /etc/nginx/proxy-headers.conf;
    }
}

server {
    listen 443 ssl;
    server_name ${AUTH_DOMAIN};
    ssl_certificate     ${CERT_DIR}/fullchain.pem;
    ssl_certificate_key ${CERT_DIR}/privkey.pem;
${admin}
    location / {
        proxy_pass http://127.0.0.1:8081;
        include /etc/nginx/proxy-headers.conf;
    }
}
EOF
}

install_pems() {
  cp -L "$LIVE/fullchain.pem" "$CERT_DIR/fullchain.pem"
  cp -L "$LIVE/privkey.pem" "$CERT_DIR/privkey.pem"
  cp -L "$LIVE/fullchain.pem" "$BACKUP/fullchain.pem"
  cp -L "$LIVE/privkey.pem" "$BACKUP/privkey.pem"
  chmod 600 "$CERT_DIR/privkey.pem" "$BACKUP/privkey.pem"
  tar -czf "$BACKUP/letsencrypt.tar.gz" -C /etc letsencrypt
}

restore_saved() {
  if [ -s "$BACKUP/letsencrypt.tar.gz" ]; then
    tar -xzf "$BACKUP/letsencrypt.tar.gz" -C /etc
  fi
  if [ -s "$BACKUP/fullchain.pem" ] && [ -s "$BACKUP/privkey.pem" ]; then
    cp "$BACKUP/fullchain.pem" "$CERT_DIR/fullchain.pem"
    cp "$BACKUP/privkey.pem" "$CERT_DIR/privkey.pem"
    chmod 600 "$CERT_DIR/privkey.pem"
    return 0
  fi
  return 1
}

renew_loop() {
  while true; do
    sleep 12h
    certbot renew --webroot -w "$WEBROOT" --quiet || true
    if [ -s "$LIVE/fullchain.pem" ]; then
      install_pems
      nginx -s reload || true
    fi
  done
}

proxy_headers
restore_saved && have_cert=1 || have_cert=0

if [ "$have_cert" -eq 1 ]; then
  write_https
  renew_loop &
  exec nginx -g 'daemon off;'
fi

write_http
nginx
certbot certonly --webroot -w "$WEBROOT" \
  --cert-name "$APP_DOMAIN" \
  --non-interactive --agree-tos --no-eff-email \
  --email "$CERTBOT_EMAIL" \
  -d "$APP_DOMAIN" -d "$AUTH_DOMAIN"
install_pems
write_https
nginx -s reload
renew_loop &
wait

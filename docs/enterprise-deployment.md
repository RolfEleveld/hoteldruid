# Deployment at enterprise scale

The Windows scheduled-task setup suits a small hotel, where one computer runs one or a few houses and someone signs in there. Larger deployments should not depend on a signed-in user.

## Windows, small hotel

Use the one-line install. The desk runs as Local Service from boot, including after a reboot, while the screen is locked, and after every user signs out. The Manager runs as a scheduled task under the deploying account. Locking the screen does not stop that task. Signing out ends an interactive task, so a night check waits until that user signs in again. After a reboot, the desk starts without that user; the Manager check waits for the next sign-in unless the task is registered with stored credentials.

## Windows, enterprise

Several houses or resorts on servers that nobody signs in to:

- Run the Manager task under a service account, or with stored credentials, so it runs without a signed-in user.
- Deploy and update through the organization's software deployment tools.
- Put the houses behind nginx with one certificate, as in [several hotels](several-hotels.md). The proxy must forward `X-Forwarded-For`, `Forwarded`, or `X-Real-IP`. Local-only update endpoints refuse a request that carries those headers.
- Use resort mode so all houses move together.

Keep the Local Service startup task for the desk. The deploying user's scheduled task runs only the Manager.

## Linux

systemd units for the houses and a systemd timer, or cron, for the Manager. Services start at boot without a signed-in user. Certificates come from `desk-certificate.sh` or from nginx.

## Containers

One compose command starts a hotel behind nginx. Several hotels run as one container each. Updates use the blue-green switch in [deployment and updates](deployment-updates.md).

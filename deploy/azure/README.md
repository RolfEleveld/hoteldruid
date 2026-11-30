# One container group

The file [container-group.yml](container-group.yml) is one Azure Container Instance group. Nginx, the hotel, and Keycloak share that group. From the browser it is one address and two names. Both names point at the group. Port 443 is the site. Port 80 answers the certificate request and then redirects to https.

| Name | What the browser gets |
| --- | --- |
| `https://hotel.example.com/` | The hotel. Pages such as `/bookings` and `/health` are the hotel’s own paths. |
| `https://auth.hotel.example.com/` | Keycloak. Sign-in, the account page, and the admin console live on this name. |

Nginx is the only container on the public address. It reads the name and forwards the hotel name to the hotel on `localhost:8080`, and the Keycloak name to Keycloak on `localhost:8081`. Those two ports are not open on the internet. The certificate is one certificate that lists both names.

The hotel writes its log to the console. `az container logs --container-name api` shows it. The hotel’s files are the Azure file share mounted at `/data`. That share is the hotel, and it is the copy to back up. Replacing the container does not delete it. Keycloak’s users are not on that share. They sit in the Keycloak database, so that database is a second backup. The certificate share only lets the proxy start again with the same certificate.

`up.ps1` reads one set of environment variables, creates the shares, writes the first hotel administrator into the Keycloak realm, and creates the group.

## Scripts that talk to this host

These scripts take the public address. They do not need the container group to be on the same machine.

```powershell
./deploy/build/scenario-test.ps1 -BaseUrl https://hotel.example.com
./deploy/build/test.ps1 -SmokeBaseUrl https://hotel.example.com
./deploy/build/desktop/Backup-HotelDruid.ps1 -BaseUrl https://hotel.example.com/
./deploy/azure/test-identity.ps1
```

`scenario-test.ps1` checks health, the page, and the static files. `test.ps1` runs that same check. `Backup-HotelDruid.ps1` downloads a hotel export through the API. `test-identity.ps1` checks that this hotel sees Keycloak and that the first hotel user is in the `administrator` group. It reads `APP_DOMAIN`, `AUTH_DOMAIN`, and the Keycloak admin credentials from the environment.

`scenario-up.ps1` and `scenario-down.ps1` start and stop a Docker stack on the machine where you run them. They do not reach this group. `up.ps1` is the script that creates the group.

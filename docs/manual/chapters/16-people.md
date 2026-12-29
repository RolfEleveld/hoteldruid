# People

## Clerk name

On Home, **Set your name**, or open **Profile**. That name is written on ledger lines. Each browser can keep its own name, which is enough when several people share one desk without signing in.

![Profile](../images/profile.png)

## Screen language

**Settings** changes the menus for this browser. English, Spanish, Italian, or German. It does not change [letters](15-letters.md) and it does not change another person's browser.

## When sign-in is on

**Users**, **User Groups**, and privileges exist when the hotel uses an identity provider. A desk with no sign-in hides that work and uses the profile name instead. Until that name is saved, the desk opens Profile and keeps the other pages closed.

The public sign-in server, [Keycloak](../../keycloak-setup.md) or another OpenID Connect provider, proves who a person is. Roles are assigned inside HotelDruid on the Access page. Putting the desk on a public address is the [deployment runbook](../../deployment-runbook.md).

Back to [Deploy](01-deploy.md).

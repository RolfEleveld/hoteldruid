# Personal access tokens

The PAT module is an add-on beside the hotel API, in the same way the Manager is a separate project in this repository and in the download. The library is `src/HotelDruid.Pat`. The API loads it. Tokens stay in the hotel data folder as one JSON file each. There is no database.

The feature is off until an administrator turns on **Allow personal access tokens** on Setup. While it is off, every PAT is refused.

## What a token is

A token is a random secret. It does not contain the user account. The hotel stores only a SHA-256 hash, with the owner, name, scopes, creation date, last use, expiry, and revoked state. The owner comes from the stored record that matches the hash.

A new token is shown once, on Profile.

## How a token is sent

The hotel API accepts the PAT as Azure DevOps does:

```
Authorization: Basic <Base64 of :PAT>
```

The username is empty. The API hashes the PAT, finds the record, and checks expiry, revocation, scopes, and the owner's current roles on every request. No JWT is issued. The hotel API does not accept the PAT as Bearer.

`/mcp` accepts:

```
Authorization: Bearer <PAT>
```

MCP then passes the same PAT to the hotel API as Basic on its callbacks. An agent configured once with a PAT can request data without an interactive sign-in.

## Scopes

Each API area has `read` and `write` (read-write). A read scope allows GET and HEAD on that area. A write scope also allows changes. `/mcp` uses POST for every call, including reads, so `mcp:read` is enough to open MCP. The hotel API callbacks still enforce read and write on each hotel area. The caller gets the user's current roles, limited by the token's scopes. A token never grants more than its user has.

When a token is saved, only API access the user currently has may be stored.

## Who manages tokens

The signed-in user creates, lists, changes, and revokes their own tokens on `/profile`, and can revoke all of their own tokens. The PAT section appears only when the allowed feature is on.

An administrator, on Access, can revoke all tokens of a user, or remove the user. An administrator cannot revoke an individual token of another user. Removing a user expires all of that user's tokens.

When a user's roles are changed, every token of that user with more access than the remaining roles expires. A token that still fits stays valid. After roles are added again, the user can change an expired token's expiration or allowed access on Profile.

Revocation takes effect on the next request.

## Storage

```
<data>/collections/personal_access_tokens/<id>.json
```

Each file holds the hash and the metadata. The secret is not written.

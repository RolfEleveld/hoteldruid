# HotelDruid.Pat

Personal access token add-on. The hotel API loads it. A token is limited by its scopes and by the owner's current roles. Token hashes stay in the hotel data folder as individual files. There is no database.

This add-on stays off until an administrator turns it on in Setup. The channel agent can sign in with a token when PAT is allowed.

## Usage hierarchy

| Piece | Role |
| --- | --- |
| Hotel API | Loads this add-on |
| This add-on | Issues, stores, and checks personal access tokens |
| Local agent and website widget tick | Can sign in with a PAT when that mode is selected |

The notes are [docs/pat.md](../../docs/pat.md). The catalog is [components/README.md](../../components/README.md).

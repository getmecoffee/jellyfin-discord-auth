# Jellyfin Discord Authentication

Sign in to Jellyfin with Discord, and synchronize library access from Discord
server roles.

## Requirements

- Jellyfin 12.4.x
- A Discord application with a bot, added to your server
  (Server Members and Presence intents; `identify` and `email` OAuth scopes)

## Setup

1. Install the plugin and open **Dashboard → Plugins → Discord Authentication**.
2. Fill in the configuration:

   | Field | Value |
   |---|---|
   | Server URL | Public URL of your Jellyfin server |
   | Client ID / Client Secret | From your Discord application |
   | Bot Token | From your Discord application |
   | Server ID | ID of the Discord server to check membership in |
   | Admin Role | Role that grants Jellyfin administrator access |
   | Library Role Mappings | Which Discord roles unlock which libraries |

3. Save. Users can then sign in with the **Sign in with Discord** button on
   the login page.

Existing installations of the predecessor plugin upgrade in place: the plugin
GUID and configuration format are unchanged, so configuration and account
links carry over.

## How it works

- Sign-in uses Discord OAuth. The user must be a member of the configured
  server and hold at least one role beyond `@everyone`, or login is denied.
- New Jellyfin accounts are created automatically, marked as
  Discord-authenticated, and given a random, unusable password — password
  sign-in is rejected for them.
- **Admin Role** holders become Jellyfin administrators with access to all
  libraries.
- Everyone else gets access only to the libraries mapped to a role they hold.
  If no Library Role Mappings are configured, role names are matched against
  library names instead.
- When a user leaves the server, their account is disabled; returning
  re-syncs their permissions. The bot's status mirrors the currently running
  Jellyfin task.
- Admins can link or unlink a Jellyfin account to a Discord user from the
  **Discord Account Linking** page; linking re-syncs that user's permissions.

## Security

- Accounts are matched by the saved Discord → Jellyfin link only. There is no
  name-based fallback: display names are attacker-controlled, so matching on
  them would let anyone adopt an existing account.
- If permission sync fails during login, no session is issued. A blank Server
  ID also denies login rather than skipping verification.
- Admin endpoints (linking, configuration data) require administrator
  permission, not just an authenticated session.
- Bot events are processed only for the configured Discord server.
- Discord link storage is synchronized for concurrent logins, admin changes,
  and XML persistence.

## Build and test

```sh
./build-plugin.sh   # builds and produces dist/ (gitignored)
dotnet run -c Release --project tests/SyncSimulation
```

## License

MIT — see [LICENSE](LICENSE).

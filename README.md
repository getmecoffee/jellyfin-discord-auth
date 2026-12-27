# Jellyfin Discord Authentication

Sign in to Jellyfin with Discord and synchronize library access from Discord
server roles. Requires Jellyfin 12.4.x.

This is a clean-room reimplementation written to be functionally compatible
with the predecessor plugin of the same name: it uses the same plugin GUID,
configuration file format, and OAuth flow, so an existing installation
upgrades in place and keeps its configuration. It is not a fork.

## Behavior

- Users sign in via Discord OAuth (`identify` + `email` scopes).
- Users must belong to the configured Discord server and hold at least one
  role beyond `@everyone`; otherwise login is denied.
- New Jellyfin accounts are created automatically with a random password and
  are marked as Discord-authenticated (password sign-in is rejected).
- Role sync: users with the configured **Admin Role** become Jellyfin
  administrators. Other users get access only to libraries mapped to a role
  they hold (Library Role Mappings). Without mappings, role names are matched
  against library names.
- Users who leave the server are disabled; returning users are re-synced.
- The bot status mirrors the currently running Jellyfin task.
- Admins can link or unlink a Jellyfin account to a Discord user from the
  **Discord Account Linking** page; linking re-syncs that user's permissions.

## Security notes

- Login matches only by the saved Discord → Jellyfin link. There is no
  name-based fallback: display names are attacker-controlled, so matching on
  them would let anyone adopt an existing account.
- If permission sync fails during login, no session is issued. A blank
  Server ID also denies login rather than skipping verification.
- New accounts get a random, unusable password and reject password sign-in.
- Admin endpoints (linking, configuration data) require administrator
  permission, not just an authenticated session.

## Fixes over the predecessor

- Library access sync no longer silently fails for users whose Discord
  display name differs from their username.
- User links are persisted before syncing; stale links are pruned.
- Roles are fetched via the Discord REST API at login, so sync works even
  when the bot gateway is disconnected.
- `EnableAllFolders` is always set explicitly (no longer left at the
  creation-time default when no admin role is configured).
- Configuration data endpoint requires admin authentication.
- Real assembly version matching the package version, so the UI reports the
  correct version.

## Build

```sh
./build-plugin.sh   # builds and produces dist/ (gitignored)
```

## Tests

```sh
dotnet run -c Release --project tests/SyncSimulation
```

## License

MIT — see [LICENSE](LICENSE).

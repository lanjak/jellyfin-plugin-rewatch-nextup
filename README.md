# Rewatch Next Up for Jellyfin

This plugin keeps Jellyfin's built-in rewatch behavior available to clients that do not send the `enableRewatching` option. An optional server-wide setting can also continue Next Up from the latest rewatch position when an episode is already marked played.

## Setting

Open **Dashboard > Plugins > Rewatch Next Up** and enable **Continue Next Up from the latest rewatch position**.

The setting is off by default. When enabled, the plugin uses the most recently played episode as the rewatch cursor. If that episode is earlier than the furthest played episode, Next Up shows the next available episode in season and episode order, even if it is already marked played. The behavior applies to every user, series, and client, including clients that request rewatching to be off.

The plugin does not change `Played`, `PlayCount`, `LastPlayedDate`, or resume position. A resumed episode already present in Next Up keeps precedence. When the setting is off, clients that omit `enableRewatching` keep the plugin's existing behavior, while explicit client values are respected.

## Install

1. In Jellyfin, go to **Dashboard > Plugins > Repositories**.
2. Add `https://raw.githubusercontent.com/lanjak/jellyfin-plugin-rewatch-nextup/main/manifest.json`.
3. Go to **Catalog**, find **Rewatch Next Up**, and install it.
4. Restart Jellyfin.

To install manually, download the ZIP package from [Releases](https://github.com/lanjak/jellyfin-plugin-rewatch-nextup/releases), extract it to `<config>/plugins/Rewatch Next Up_<version>/`, and restart Jellyfin.

To stop the plugin, disable it in **Dashboard > Plugins** and restart Jellyfin.

## Compatibility

| Plugin | Jellyfin |
| ------ | -------- |
| 1.0.0.0 | 12.2 |
| 1.1.0.0 | 12.2 |

## Build

The build uses the .NET 10 SDK:

```sh
dotnet publish -c Release -o out
```

## Test

`e2e_test.py` starts a temporary Jellyfin container with a three-episode test series and verifies the plugin's base behavior. You need Docker and FFmpeg.

```sh
python3 e2e_test.py jellyfin/jellyfin:12.2.0 out
```

## Release

`release.sh` builds the plugin, updates `manifest.json`, creates a versioned ZIP, publishes a GitHub release, and commits the manifest and metadata updates. Set `REWATCH_NEXT_UP_REPO=owner/repo` to publish to a fork; set `REWATCH_NEXT_UP_REMOTE` if the fork's Git remote is not `origin`. Both default to the upstream repository and `origin`, respectively.

```sh
./release.sh 1.1.0.0 12.2.0.0 "Add optional latest rewatch position continuation"
```

## License

GPL-3.0. See [LICENSE](LICENSE).

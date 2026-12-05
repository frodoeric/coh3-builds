# coh3-builds

The build-order website for Company of Heroes 3 at **https://coh3builds.com**.

> **Work in progress.** The site is live and changes often; parts of this repository are still being moved in and
> tidied up. Issues and ideas are welcome.

- **Build orders with a voice alarm.** Browse, customize and share builds. While you play, the alarm runs in your
  browser (works best on a phone next to the screen) and speaks each step a few seconds before it is due ("In 10
  seconds: 2 Panzergrenadier"), with beeps when it is time. Steps can be units, base buildings, global or squad
  upgrades, free text, or choices that depend on what the opponent does. An optional late-game loop repeats the last
  steps every few minutes. The site and the voice speak English, Português, Español, Deutsch, Русский, 日本語, 한국어
  and 中文.
- **Accounts.** Log in to publish builds, keep them on your profile with your CoH3 nickname (and an optional
  coh3stats link), and save other people's builds. A confirmed email lets you reset a forgotten password.
- **Likes.** One like per visitor, no login needed; the most liked builds are highlighted.
- **Import a build from a replay.** Upload a `.rec` file and get every human player's build order and complete build
  sequence, ready to edit and publish. The file is read and deleted right away; nothing from it is stored.

Unofficial fan tool, not affiliated with Relic Entertainment or SEGA.

## Layout

```
src/Coh3Builds.GameData/   game data: coh3-data blueprint index and catalogs, portraits from a local game install,
                           replay JSON and the per-player build order
src/Coh3Builds.Site/       ASP.NET Core minimal API + static page (wwwroot/), the voice alarm in alarm.js
tests/                     xUnit tests for both projects
tools/replay-cli/          tiny Rust CLI that parses a .rec with the vault crate and prints it as JSON
alarm-builds/              the base builds shipped with the site
```

## Run it locally

Needs the .NET 9 SDK.

```
dotnet build
dotnet test
dotnet run --project src/Coh3Builds.Site
```

Then open http://127.0.0.1:5180. Locally the site keeps builds and accounts in SQLite under
`%LOCALAPPDATA%\coh3-scout\`, downloads the unit data from coh3-data on first start (about 230 MB, cached), and shows
unit portraits read from the game if Company of Heroes 3 is installed through Steam (set `Game:InstallPath` in
`appsettings.json` otherwise). Without the game, units show colored badges instead.

Replay import needs the replay reader. With Rust installed:

```
cd tools/replay-cli
cargo build --release
```

The site finds `tools/replay-cli/target/release/replay-cli` on its own (or set `Site:ReplayCli`).

The Firestore tests run only against the Firestore emulator (`FIRESTORE_EMULATOR_HOST`); without it they are skipped.

### Configuration

Set in `src/Coh3Builds.Site/appsettings.json` or as environment variables (`Site__PublicUrl=...`). Everything is
optional locally.

<!-- AUTO-GENERATED: configuration keys read in src/ -->
| Key | Default | What it does |
|-----|---------|--------------|
| `Site:DatabasePath` | `%LOCALAPPDATA%\coh3-scout\build-site.db` | SQLite file for builds and accounts |
| `Site:Store` | SQLite | `firestore` to use Firestore instead |
| `Site:FirestoreProject` | — | Firestore project when `Site:Store` is `firestore` |
| `Site:BaseBuildsFolder` | `../../alarm-builds` | Folder with the base builds |
| `Site:CatalogFile` | — | Exported catalog to read instead of downloading coh3-data |
| `Site:BlueprintMapFile` | `pbgids.json` next to the catalog file | Blueprint names used by replay import |
| `Site:ReplayCli` | found under `tools/replay-cli/target/release/` | Path to the replay reader |
| `Site:LocalGameIcons` | `true` | Show portraits read from the installed game |
| `Site:CurrentPatch` | `3.0.4` | Game patch shown as current |
| `Site:BalancePatch` | `3.0.3` | Builds older than this are flagged as possibly outdated |
| `Site:PublicUrl` | `https://coh3builds.com` | Base of the links in emails |
| `Site:LikeKey` | created once in the local database | Base64 key (≥ 32 bytes) for the likes/usage hashes; required when hosted |
| `Site:Limits:PerNetworkPerDay` / `PerDay` / `MaxBuilds` | built in | Limits on new builds |
| `Site:BehindProxy` | `false` | Trust the last `X-Forwarded-For` entry |
| `Site:EdgeZone` | `coh3builds.com` | Zone whose Cloudflare Worker may pass the visitor's IP |
| `Email:ResendApiKey` | — | Resend API key; without it emails are only logged |
| `Email:From` | `coh3builds <no-reply@coh3builds.com>` | Sender of the emails |
| `Game:InstallPath` | found through Steam | Company of Heroes 3 install folder |
<!-- /AUTO-GENERATED -->

## How it is hosted

A service that scales to zero, with Firestore, behind a Cloudflare Worker that serves the coh3builds.com domain and passes
the visitor's address on. The image carries an exported unit catalog and portraits, so it never downloads coh3-data and
starts in about a second. Deployment and CI live in a separate private repository.

## Credits

- Unit, building, upgrade and battlegroup data: [cohstats/coh3-data](https://github.com/cohstats/coh3-data) (MIT).
- Replay parsing: [vault](https://github.com/ryantaylor/vault) (MIT).
- Format references (not dependencies): [AOEMods.Essence](https://github.com/aoemods/AOEMods.Essence) for the `.sga`
  archive layout and [coh3-image-extractor](https://github.com/cohstats/coh3-image-extractor) for the RRTEX texture
  format; textures are decoded with [BCnEncoder.Net](https://github.com/Nominom/BCnEncoder.NET) (MIT).
- Unit portraits © Relic Entertainment / SEGA. They are read from a local game install and are never stored in this
  repository.

Company of Heroes is a trademark of SEGA. This project is not affiliated with or endorsed by Relic Entertainment or
SEGA.

## License

Source code: [MIT](LICENSE). Game content belongs to Relic Entertainment / SEGA and is not covered.
See [CONTRIBUTING.md](CONTRIBUTING.md) to help.

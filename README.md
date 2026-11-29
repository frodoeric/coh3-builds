# coh3-builds

The build-order website for Company of Heroes 3 at **https://coh3builds.com**.

> **Work in progress.** The site is live and changes often; parts of this repository are still being moved in and
> tidied up. Issues and ideas are welcome.

- **Build orders with a voice alarm.** Browse, customize and share builds. While you play, the alarm runs in your
  browser (works best on a phone next to the screen) and speaks each step a few seconds before it is due ("In 10
  seconds: 2 Panzergrenadier"), with beeps when it is time. Steps can be units, base buildings, global or squad
  upgrades, free text, or choices that depend on what the opponent does. An optional late-game loop repeats the last
  steps every few minutes. English and Portuguese voices.
- **Accounts.** Log in to publish builds, keep them on your profile with your CoH3 nickname (and an optional
  coh3stats link), and save other people's builds.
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

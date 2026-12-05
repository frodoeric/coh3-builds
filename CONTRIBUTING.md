# Contributing

Thanks for helping! Bug reports, build orders and pull requests are welcome.

## Getting started

```
dotnet build
dotnet test
dotnet run --project src/Coh3Builds.Site    # http://127.0.0.1:5180
```

The first start downloads unit data from coh3-data (about 230 MB, cached). Unit
portraits only show when Company of Heroes 3 is installed locally. The Firestore
tests are skipped unless `FIRESTORE_EMULATOR_HOST` points at the emulator.
The replay parser (`tools/replay-cli`) needs a Rust toolchain: `cargo build --release`.

## Rules

- Never commit game assets (portraits, `.sga`/`.rrtex` files, exported catalogs) or
  replays (`*.rec`). `publish/` and `replays/` are ignored for that reason.
- Never commit secrets. Keys such as `Email:ResendApiKey` or `Site:LikeKey` go in
  user-secrets or environment variables, not in `appsettings.json`.
- Base builds in `alarm-builds/` must not name real players.
- Add or update tests for behaviour changes and keep `dotnet test` green.
- The UI text is English; translations live in `src/Coh3Builds.Site/wwwroot/i18n/`.

## Pull requests

Keep them small and focused, describe what changed and how you checked it.
By contributing you agree that your contribution is licensed under the MIT License.

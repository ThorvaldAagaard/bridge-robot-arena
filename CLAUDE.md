# ABRA - Aagaard's Bridge Robot Arena

Guidance for Claude Code. This repository is **public**: no private addresses, hosts, tokens, e-mail addresses or names of
other robots' authors in code, comments, commits or documentation.

## Decisions that stand
- **Everything goes over HTTP.** ABRA never starts a robot. A Windows Table Manager robot runs behind `Abra.TmSeatApi`.
- **No database and no account needed.** All data is files in `data/`. Discord, mail and the like are optional settings.
- **The name** "ABRA - Aagaard's Bridge Robot Arena" and the version stay visible on every page, in the logs and in the PBN.
- **Licences:** GPLv3; `src/SeatApi`, `src/Abra.Pbn` and `samples` are MIT, so they may not use code from the GPL parts.
- **Cadabra** (`src/Cadabra`) is to become its own repository: it may use `Abra.Pbn` only, and talks to ABRA over HTTP.
- The sample robots and `docker compose up -d` must work with no settings at all.

## Work
- Test: `dotnet test Abra.slnx`. Two tests need `BIGDEAL_EXE` and one needs Python, and are skipped without it.
- Run from source: `docker compose -f docker-compose.yml -f docker-compose.build.yml up -d --build`.
- A change to what a robot is asked or may answer goes into `docs/SeatRobotApi.md` in the same commit; a change a user sees,
  into `README.md`.
- Try installation changes on Linux too: who owns the files in `data` only shows there.

## Release
1. Set the version in `Directory.Build.props`, `docker-compose.yml`, `.env.example` and `src/Cadabra/README.md`, and commit.
2. Tag `v1.2.3` and push **only the tag**. GitHub tests, builds the images for amd64 and arm64, publishes them on ghcr.io, and
   makes the release with the Windows download.
3. When all images can be downloaded without signing in, push `main`. `docker-compose.yml` on `main` is what people install, so
   it must never name images that do not exist. A **new** image starts private: its owner makes it public once, in the browser.
4. Never move a published tag; make a new version.
5. Try the published version on a Linux computer **without a swap file**, with every container healthy.

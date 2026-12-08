# Changelog

## 0.2.0

- `Toaba.GameData` loads the game data deployed to a bookmark, set in Project Settings → Toaba,
  and keeps it on the device. The first launch waits for the whole deploy; later launches start
  from the device, offline too. A newer deploy is downloaded in the background, only the files
  that changed, and used from the next launch or from `ApplyAsync`. Code generated from the
  bookmark's templates reads each deploy into typed classes, which `All`, `Get`, `TryGet`, `Find`
  and `TryFind` return; a reference resolves in the deploy it was read from. The reads throw
  `game_data_not_loaded` until the first load. A first launch below the deploy's minimum version
  throws `update_required`.
- `Toaba.Content.SetBucketToken` reads a private bucket with one of its tokens, also for
  Addressables. A read without a valid token throws `unauthenticated`.
- Errors follow the API's one shape, `{"error": code}`, also for a request Toaba can't parse, an
  unknown route or a failure on its side; `ToabaException.Status` now reads 400 for
  `validation_failed`, `last_identity`, `email_conflict` and `not_anonymous`, and 503 for a busy
  session. Match errors by `Code`, not `Status`.
- `Toaba.Status.MinVersion` and `UpdateRequired`, with `UpdateRequiredChanged`: whether this
  build is older than the minimum version set in the dashboard.
- `Toaba.Clock.UtcOffset`, the UTC offset the game's days follow, and `NextReset` overloads that
  use it.

- `Toaba.Content`: downloads the files of a bucket's tag to the device and keeps them up to date.
  Files are checked against their SHA-256, downloads resume and run in parallel, sets share
  files with the same bytes, and files no set uses are deleted. `GetUrl` gives a file's URL for
  games in the browser, where content isn't downloaded.
- Addressables (2.0 or later) can load its remote bundles from Toaba: `Toaba.ContentPath` gives the
  profile's load path, `ToabaBundleProvider` loads bundles from the downloaded content and
  downloads the missing ones, and **Tools → Toaba → Set Up Addressables** configures the project.

## 0.1.0

- Project Settings → Toaba (also **Tools → Toaba → Settings**) for the app ID and publishable key.
- `Toaba.Players`: sign in as a guest, with an email code, with a Google or Apple ID token, or in
  the browser on desktop and WebGL; add an email, Google or Apple to the signed-in player.
- The session is restored at startup, refreshed before it expires, and saved per profile:
  encrypted with DPAPI on Windows, in the Keychain on macOS, in an owner-only file on Linux, and in
  localStorage on WebGL.
- Read and update the player, delete the account, and sign out on this device or everywhere.
- `Toaba.Clock`: Toaba's time for daily and weekly resets, event windows and countdowns, synced on
  first use, when the game resumes, and every 5 minutes in the foreground. `TryGetUtcNow` never
  reads the device clock; `DeviceSkew` gives the device clock's offset, and `DeviceClockChanged`
  reports when it moves.
- `Toaba.Status`: whether the app is in maintenance, read with the clock's sync.
- Players requests describe the game: platform, OS, device, manufacturer, build, SDK version,
  locale, and an install ID.

# Toaba for Unity

The Unity SDK for [Toaba](https://toaba.io), the PaaS for live games. It requires Unity 6 or
later. The SDK handles player sign-in, server time, and content downloads; Addressables support
is planned.

## Install

In Unity, open **Window → Package Manager**, select **+ → Install package from git URL**, and enter:

```text
https://github.com/toaba-io/toaba-unity.git
```

Then open **Tools → Toaba → Settings**, select **Set up Toaba**, and enter your app's ID and
publishable key from the [dashboard](https://app.toaba.io).

## Sign players in

```csharp
await Toaba.Players.ReadyAsync();
if (!Toaba.Players.IsSignedIn)
    await Toaba.Players.SignInAnonymouslyAsync();
Debug.Log(Toaba.Players.PlayerId);
```

The SDK saves the session on the device and refreshes it when needed. The
[Unity guide](https://docs.toaba.io/docs/engines/unity) covers email codes, Google and Apple, and
keeping a guest's progress.

> [!WARNING]
> Guest accounts are stored on a single device and, by default, are deleted after 30 days of
> inactivity. Anyone with your publishable key can create them. See
> [anonymous players](https://docs.toaba.io/docs/players/anonymous).

## Server time

`Toaba.Clock` gives Toaba's time, so players can't move daily resets, event windows, or
countdowns by changing the device clock. It syncs on first use, whenever the game resumes, and
every 5 minutes while the game is in the foreground. Until it's synced, it retries sooner: after
2, 5, 15, 30, 60, and 120 seconds, then every 5 minutes.

```csharp
await Toaba.Clock.SyncAsync();
var reset = Toaba.Clock.NextReset(TimeSpan.Zero); // midnight in the game's time zone
Debug.Log($"Next reset in {Toaba.Clock.Remaining(reset)}");
if (Toaba.Clock.IsOpen(eventStart, eventEnd))
    ShowEvent();
```

`NextReset` without an offset uses `UtcOffset`, the one set in the dashboard.

## Time and cheating

Players move the device clock forward to skip timers and claim daily rewards again. Use
`Toaba.Clock`, not `DateTime.Now`, for anything time-gated:

- Gate rewards, timers, and event access on `TryGetUtcNow`. It returns only Toaba's time. It
  returns false before the first sync, and after a resume that found the device clock moved, until
  the next sync lands. `UtcNow` falls back to the device clock and is for display. `NextReset`,
  `IsOpen`, and `Remaining` throw until the clock is synced, so check `IsSynced` first.
- `DeviceSkew` is how far the device clock was ahead of Toaba's at the last sync.
  `DeviceClockChanged` is raised when, on resume or at a sync, the device clock has moved by more
  than 5 seconds against real time. Both are signals; the game decides what to do about them.

```csharp
if (Toaba.Clock.TryGetUtcNow(out var now) && now >= nextDailyReward)
    ClaimDailyReward();
```

A check in the game raises the bar, but a modified game can skip it. Check anything of real value
on a server too.

## Maintenance and updates

Turn on maintenance or set a minimum game version in the dashboard, and the game learns it with
the clock's next sync. Both are advice only: Toaba keeps answering sign-in and content requests,
so the game decides what to show.

```csharp
Toaba.Status.MaintenanceChanged += inMaintenance => maintenanceBanner.SetActive(inMaintenance);
Toaba.Status.UpdateRequiredChanged += required => updateScreen.SetActive(required);
```

`UpdateRequired` is true when `Application.version` is below `MinVersion`, compared number by
number: 1.4 equals 1.4.0, and v1.4.0-beta reads as 1.4.0. `InMaintenance` and `UpdateRequired` are
false until the first sync.

## Content

`Toaba.Content` downloads the files of a bucket's tag to the device and keeps them up to date.

```csharp
var content = Toaba.Content.Set("production", "main", "live");
var update = await content.CheckAsync();
if (update.DownloadCount > 0)
    await content.DownloadAsync(new Progress<ContentProgress>(
        progress => bar.value = (float)progress.BytesDone / progress.BytesTotal));
if (content.TryGetLocalPath("characters/hero.bundle", out var path))
    hero = AssetBundle.LoadFromFile(path);
```

- A file counts as downloaded once it matches its SHA-256. A download that stopped resumes where
  it stopped, and paths with the same bytes share one file.
- The set stays on the release it has until `DownloadAsync` completes, so `TryGetLocalPath` answers
  from a whole release, offline too.
- `GetLocalPathAsync` gives one file's place on the device, downloading it first when it isn't
  there. It takes the file from the newest release the set knows and leaves the set on the release
  it has.
- A failure throws a `ToabaException` whose code is `network_error`, `not_found`, `disk_full`,
  `hash_mismatch`, or `storage_error`.
- A download that moves the set to a new release deletes the files no set uses any more, and
  `CleanAsync` does the same on request. A set that isn't opened for 150 days is removed.
  `RemoveAsync` removes a set, and `Toaba.Content.RemoveUnusedSetsAsync` removes every set the game
  hasn't opened since it started.

`CheckAsync` and `DownloadAsync` take a `pathPrefix` to count and fetch only the paths that start
with it.

> [!WARNING]
> `DownloadAsync` with a `pathPrefix` fetches only the paths that start with it, but it still moves
> the set to the tag's new release and deletes the old release's files that the new one doesn't
> have. Files outside the prefix that changed in the new release are then missing until they are
> downloaded too, so download every prefix the game loads from.

In the browser, files are held in memory, so the download calls throw `NotSupportedException`
there. Load a file from its URL instead. The URL redirects to the stored file, which never changes,
so the browser caches it:

```csharp
var request = UnityWebRequestAssetBundle.GetAssetBundle(content.GetUrl("characters/hero.bundle"));
```

## Development

`TestProject~` is a small Unity project that loads the SDK from this folder. To run the tests
without opening the Editor:

```sh
Unity -batchmode -nographics -projectPath TestProject~ -runTests -testPlatform EditMode \
  -testResults TestProject~/Logs/results.xml -logFile -
```

Or open `TestProject~` in Unity and use **Window → General → Test Runner**.

## License

Apache-2.0, see [LICENSE.md](LICENSE.md). The license covers this SDK only; it grants no right to
use the Toaba name or logo.

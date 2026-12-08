# Toaba for Unity

The Unity SDK for [Toaba](https://toaba.io), the PaaS for live games. It requires Unity 6 or
later. The SDK handles player sign-in, server time, game data, content downloads, and Addressables.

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

## Game data

`Toaba.GameData` loads the game data deployed to a bookmark in the dashboard, such as each
template's instances, and keeps it on the device. Enter the bookmark in **Project Settings →
Toaba**; it's `production` when empty. The game reads it as classes generated from the bookmark's
templates.

```csharp
await Toaba.GameData.LoadAsync();
foreach (var hero in Toaba.GameData.All<Hero>())
    Debug.Log($"{hero.Number}: {hero.Title}");
var knight = Toaba.GameData.Find<Hero>("knight");
var rival = knight.Rival.Value;
var settings = Toaba.GameData.Get<Settings>();
```

- The first launch waits for the whole deploy. Later launches start from the deploy on the device,
  offline too, and check for a newer one in the background, again whenever the game returns to
  the foreground.
- A newer deploy is downloaded in full, each file checked against its SHA-256, and used from the
  next launch. To use it sooner, call `ApplyAsync` at a moment the game chooses, such as between
  matches; `HasUpdate` and `UpdateDownloaded` say when one is ready. The game never reads two
  deploys mixed.
- A deploy that needs a newer build than `Application.version` isn't downloaded, and the game keeps
  the data it has.
- `LoadAsync` fails only when the device has no game data yet. It throws a `ToabaException` whose
  code is `network_error`, `not_found` when the bookmark serves nothing, `update_required` when the
  deploy needs a newer build, `hash_mismatch`, `disk_full`, or `storage_error`. Until it completes,
  the reads throw `game_data_not_loaded`, and `TryGet` and `TryFind` return false.
- `All` gives a template's instances by number, `Get` and `TryGet` one by number, `Find` and
  `TryFind` one by its key parameter, and `Get` with no number a singleton. A missing instance
  throws `not_found`. Once loaded, the reads can be called from any thread.
- The game reads each deploy into the generated classes when it moves to it. Objects already read
  keep the values of their deploy, and a reference such as `knight.Rival` resolves in it.
- Generated code reads data of other definitions too: a value the data lacks, or one of another
  type, reads as the parameter's default, or its type's empty value when it has none, with a
  warning logged once per template and parameter; a value set value the code doesn't know reads
  as 0. In the editor and development builds, a warning says when the bookmark's data was deployed
  from definitions different from the ones the code was generated from.

In the browser, the game data is kept in IndexedDB under `Application.persistentDataPath`. The SDK
asks the browser to save it after each download, unless the page sets
`autoSyncPersistentDataPath`, which saves every write.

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
- A failure throws a `ToabaException` whose code is `network_error`, `not_found`,
  `unauthenticated`, `disk_full`, `hash_mismatch`, or `storage_error`.
- A download that moves the set to a new release deletes the files no set uses any more, and
  `CleanAsync` does the same on request. A set that isn't opened for 150 days is removed.
  `RemoveAsync` removes a set, and `Toaba.Content.RemoveUnusedSetsAsync` removes every set the game
  hasn't opened since it started.

`CheckAsync` and `DownloadAsync` take a `pathPrefix` to count and fetch only the paths that start
with it.

> [!WARNING]
> `DownloadAsync` with a `pathPrefix` still moves the set to the tag's new release and deletes the
> old release's files that the new one doesn't have. Files outside the prefix that changed in the
> new release are then missing until they are downloaded too, so download every prefix the game
> loads from.

In the browser, files are held in memory, so the download calls throw `NotSupportedException`
there. Load a file from its URL instead. The URL redirects to the stored file, which never changes,
so the browser caches it:

```csharp
var request = UnityWebRequestAssetBundle.GetAssetBundle(content.GetUrl("characters/hero.bundle"));
```

### Private buckets

A private bucket is read with one of its tokens, which you create in the dashboard. Give the token
to the SDK before the bucket's first read, and before the first Addressables call when Addressables
loads from the bucket:

```csharp
Toaba.Content.SetBucketToken("production", "main", "toaba_bkt_...");
```

Every set of the bucket then sends it. A read without a valid token throws a `ToabaException` whose
code is `unauthenticated`. The token goes only to Toaba, not to the stored file a download is
redirected to. In the browser, add the header `Authorization: Bearer <token>` to the request for a
`GetUrl` URL.

> [!WARNING]
> A token shipped in a build can be extracted from it. A private bucket keeps its content from the
> public and from scrapers, not from someone who unpacks the game.

## Addressables

With the Addressables package (2.0 or later) installed, Addressables can load its remote bundles
from a Toaba environment, bucket and tag. The bundles go through the content downloads above, so
each bundle is checked against its SHA-256 and stored once.

1. In **Project Settings → Toaba**, enter the content environment, bucket and tag. To load from
   another set at run time, set `ContentPath.Environment`, `Bucket` or `Tag` before the first
   Addressables call.
2. Run **Tools → Toaba → Set Up Addressables**. It sets the active profile's `Remote.LoadPath` to
   `{Toaba.ContentPath.LoadPath}/[BuildTarget]` and makes the groups that load from that path use
   `ToabaBundleProvider`. Run it again after adding a group that loads from it.
3. In the Addressables settings, turn on **Build Remote Catalog** and set its build and load paths
   to `Remote.BuildPath` and `Remote.LoadPath`. Keep **Player Version Override** set to a value
   that changes only when the game's code does, such as the game's version. New Addressables
   settings start with `[UnityEditor.PlayerSettings.bundleVersion]`. Addressables names the remote
   catalog after this value, and an installed game asks only for the name it was built with.
   When the override is empty, the name is the build time, so installed games never find a new
   content build.
4. Delete the remote build folder (`ServerData` by default), build the Addressables content, then
   upload the folder and tag the release:

```sh
toaba assets sync ServerData production/main --delete --release v1.4 --tag live-1.4 --yes
```

A clean folder and `--delete` keep earlier builds' bundles out of the release. Without them the
download at launch fetches those bundles too.

A release built this way holds the catalog and bundles of one client version, so use a tag for
each client version, such as `live-1.4`. To retire a client version, raise the minimum version in
the dashboard. `Toaba.Status.UpdateRequired` is then true in games below it.

Run this once, when the game starts:

```csharp
ContentPath.Tag = "live-" + Application.version; // the tag of this client version
var content = ContentPath.Set;
var bundles = ContentPath.BuildTarget + "/"; // this platform's folder in the release
var update = await content.CheckAsync(bundles);
if (update.DownloadCount > 0) // show update.DownloadBytes first
    await content.DownloadAsync(progress, bundles);

var catalogs = await Addressables.CheckForCatalogUpdates().Task;
if (catalogs.Count > 0)
    await Addressables.UpdateCatalogs(catalogs).Task;
```

Addressables also updates the catalog itself when it initializes, unless **Only Update Catalogs
Manually** is on. A bundle that isn't on the device is downloaded when Addressables first loads
it. `Addressables.GetDownloadSizeAsync` and `DownloadDependenciesAsync` work as usual and count a
bundle on the device as needing no download.

- If the tag moves to a new release while the game runs, loading a bundle that isn't on the
  device can fail with `not_found`.
- A bundle compressed with LZMA is decompressed into memory in full when it's loaded from a file.
  Use LZ4 for the groups that load from Toaba.
- A load with `WaitForCompletion` fails for a bundle that isn't on the device, because a download
  can't run while the main thread waits. Download the bundle first.
- The SDK wraps `Addressables.InternalIdTransformFunc` and `Addressables.WebRequestOverride` before
  the first scene loads. A game that sets its own must set them earlier, for example in a
  `RuntimeInitializeOnLoadMethod` for `AfterAssembliesLoaded`, or call
  `ContentPath.TransformInternalId` and `ContentPath.AddKey` from its own.
- Telling a download-only request from a load relies on a type inside Addressables 2.x. The SDK's
  tests check it against the installed version.
- In the browser, Addressables downloads and caches the bundles itself, and the SDK only adds the
  app's key to the requests. Skip `CheckAsync` and `DownloadAsync` there.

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

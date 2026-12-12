# Changelog

## 0.2.0

- `Toaba.GameData`: the game data of the player's channel, kept on the device and updated in the
  background, also when a sign-in or sign-out moves the player to another channel.
- `Toaba.GameData.Channel` and `Bookmark`: where the loaded game data comes from.
- `Toaba.GameData.UpdateAsync`: moves to the newest game data at once.
- `Toaba.Functions.CallAsync`: calls the app's functions as the signed-in player, and starts a game data download when a function read newer data.
- **Tools → Toaba → Generate Functions Code** builds the functions project set in Project Settings → Toaba and writes a method for each function, with copies of their types, into `Assets/Toaba/Generated/Functions/`.
- Generated game data code: typed reads with `All`, `Get`, `TryGet`, `Find` and `TryFind`.
- Ownable templates implement `IOwnable`, counters are `PlayerCounter` properties, and an ownable
  parameter is a `Ref<IOwnable>`.
- **Tools → Toaba → Generate Game Data Code** writes that code into `Assets/Toaba/Generated/GameData/`.
  The same code also compiles outside Unity.
- `Toaba.Content`: downloads a bucket's tag to the device and keeps it up to date.
- `Toaba.Content.SetBucketToken` for private buckets.
- Addressables load remote bundles from Toaba; **Tools → Toaba → Set Up Addressables**.
- `Toaba.Status.MinVersion` and `UpdateRequired`, with `UpdateRequiredChanged`.
- `Toaba.Clock.UtcOffset`, and `NextReset` overloads that use it.
- Errors have one shape, `{"error": code}`; match them by `Code`, not `Status`.

## 0.1.0

- Project Settings → Toaba for the app ID and publishable key.
- `Toaba.Players`: sign in as a guest, with an email code, with Google or Apple, or in the browser.
- Add an email, Google or Apple to the signed-in player.
- Sessions are restored at startup, refreshed before they expire, and stored securely per
  platform.
- Read and update the player, delete the account, and sign out here or everywhere.
- `Toaba.Clock`: Toaba's time for resets, event windows and countdowns.
- `Toaba.Status`: whether the app is in maintenance.
- Requests describe the game's platform, device, build, SDK version and locale.

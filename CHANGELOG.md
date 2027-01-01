# Changelog

## 0.13.0

- `Offers.Status(offer)`: whether the player can buy an offer, and how many more.
- `Offers.BuyAsync(offer)`: buys an offer.
- Function calls go on after the game was in the background for long.

## 0.12.0

- An offer has one counter, `bought`.
- New functions projects use `Toaba.Functions` 0.8.0.
- Breaking: regenerate your game data code.

## 0.11.0

- Collectibles replace ownable items: `IOwnable` is now `ICollectible`.
- `Collectibles`: some collectibles with quantities, as rewards and costs in game data hold them.
- `IOffer`: an offer's `Price`, `Gives` and `Limit`.
- `State.Bought(offer)`: how many of an offer the player ever bought.
- New functions projects use `Toaba.Functions` 0.7.0.
- Breaking: regenerate your game data code.

## 0.10.0

- Campaigns can take each player through steps, such as a gift and then an offer for 3 days. Gifts show in `State` as
  they arrive.

## 0.9.3

- After a function changes the player's items or counters, the game gets the campaigns that now apply to them right
  away, instead of within a minute.

## 0.9.2

- Internal cleanup of how live game data is read. Nothing changes for games.

## 0.9.1

- The editor finds a .NET SDK installed with mise.

## 0.9.0

- Campaigns can make instances live: `GameData` has them while they're live for the player.
- `LiveOps.Live<T>()`: the live instances and when each ends.
- `LiveOps.Claimable<T>()`: the instances that ended and can still be claimed.
- `ErrorCodes.NotLive`: a function refused an instance that isn't live.
- New functions projects use `Toaba.Functions` 0.6.0.

## 0.8.0

- Game data reads have the values that live campaigns change for the signed-in player.
- A campaign's start or end arrives as a game data update: `GameData.HasUpdate`, `UpdateDownloaded` and `ApplyAsync`.
- `GameData.LoadAsync` waits up to 3 seconds for what's live. Sign the player in before it.
- `GameData.UpdateAsync` also gets what's live, and `RequireSameGameData` refuses a call when it changed.
- New functions projects use `Toaba.Functions` 0.5.1.

## 0.7.0

- The editor signs in with your Toaba login; generating game data code needs it.
- Tools → Toaba → Open Window picks the app and the game data bookmark, and generates its code.
- The Toaba window opens when the editor starts, unless Show at startup is off.
- The window's Functions card creates the project in Assets/Functions and deploys it; invocations update as you edit.
- Invoking a function that returns a string gives its text.
- The window's Content card sets up Addressables and releases its content to Toaba.

## 0.6.0

- Dashboard channel and attribute changes reach the game at launch and on return to the foreground.
- `Players.ReadyAsync` and `GameData.LoadAsync` wait up to 3 seconds for the saved session's refresh.
- After a channel move, `GameData.LoadAsync` waits for the new channel's game data.
- `SignedOut` can fire at launch, on return to the foreground or on a profile switch when Toaba ended the session.
- Two copies of the game on one device share one session.
- Breaking: `Clock` reads that need a sync throw `ToabaException` with `ErrorCodes.ClockNotSynced`.
- Breaking: calls that need a signed-in player throw `ToabaException` with `ErrorCodes.NotSignedIn`.

## 0.5.0

- Reading a player record logs a warning when a value has the wrong type.
- `ErrorCodes.RecordLimitExceeded`; `NotFound` also covers a function's `Find`.
- A function call reads again only the items, counters or records it changed before it returns.

## 0.4.0

- `Toaba.State.All`, `Find`, `TryFind` and `Get` read the player's records of player data templates.
- Records load and catch up with the state, and raise `Changed` as items and counters do.
- A reference in a record resolves in the game data in use.
- Breaking: regenerate your game data code. Code generated before 0.4.0 fails to compile with "Only records may inherit from records".

## 0.3.0

- `Counter.ExpireTime`: when the counter resets to 0.
- `Toaba.State` reads a counter as 0 once it has reset and raises `Changed` at that moment.

## 0.2.0

- `Toaba.GameData`: the game data of the player's channel, kept on the device and updated in the
  background, also when a sign-in or sign-out moves the player to another channel.
- `Toaba.GameData.Channel` and `Bookmark`: where the loaded game data comes from.
- `Toaba.GameData.UpdateAsync`: moves to the newest game data at once.
- `Toaba.Functions.CallAsync`: calls the app's functions as the signed-in player, and starts a game data download when a function read newer data.
  Each call runs its function once, even when the connection drops: the SDK asks again for the answer, and calling again
  with the same arguments continues a call that got none.
- `Toaba.Functions.CallAsync(route, routeValues, args, cancellation)`: calls a function by its route, such as
  `shop/{id}`, with its values filled in and escaped. The generated methods use it.
- `Toaba.Functions.ResumeAsync`: finishes the calls whose answers the game didn't get, and returns those answers as
  `ResumedCall`s, with `Name`, `Is`, `Argument`, `Result` and `Error`. Call `ResumeAsync` after sign-in at launch.
- `Toaba.State`: the signed-in player's items and counters, held in memory, read with `Quantity`, `Counter` and
  `Owned`. Call `LoadAsync` once after sign-in: a function call then returns once the state holds what the function
  changed, the state catches up with changes made elsewhere when the app returns to the foreground, signing out clears
  it, and the next player's is loaded in its place. `Changed` is raised when the state is loaded, changes or is cleared.
- `ErrorCodes.InsufficientQuantity` and `StateNotLoaded`.
- `ErrorCodes.PlayerLimitReached` and `InvocationLimitReached`.
- **Tools → Toaba → Generate Functions Code** builds the functions project set in Project Settings → Toaba and writes a method for each function, a matcher for its resumed calls, and copies of their types into `Assets/Toaba/Generated/Functions/`.
  Generating functions code refuses a description newer than it reads and asks to update the SDK.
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

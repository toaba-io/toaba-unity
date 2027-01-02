# Changelog

## 0.15.0

- `Mailbox`: the player's mail, such as news and gifts.
- `Mailbox.Arrived`: raised for each mail that arrives while the game runs, within moments of it being sent.
- `Status`: maintenance and the minimum version reach a signed-in player within seconds. While connected, the SDK no longer asks every 5 minutes.
- `Mailbox.MarkReadAsync` and `Mailbox.DeleteAsync`: show right away, and go back if the call fails.

## 0.14.0

- `Offers.BuyAsync` buys offers for real money, on a page in the browser.
- `OfferPrice.Usd` and `Offers.PriceText`: an offer's price in real money.
- `Offers.Completed`: raised with what the player got when they pay later.

## 0.13.1

- Journeys that a purchase starts are live right after it.

## 0.13.0

- `Offers.BuyAsync`: buys an offer.
- `Offers.Status`: whether the player can buy an offer, and how many more.
- `Offers.Changed`: raised when an offer's status may have changed.
- Function calls continue after a long time in the background.
- `ResumedCall.Result<string>` returns a text answer as it is.
- A request is never sent as a player who signed in since.
- An answer cut short throws `unexpected_response`.

## 0.12.0

- An offer has one counter, `bought`.
- New functions projects use `Toaba.Functions` 0.8.0.
- Breaking: regenerate your game data code.

## 0.11.0

- Collectibles replace ownable items: `IOwnable` is now `ICollectible`.
- `Collectibles`: collectibles with quantities, for rewards and costs.
- `IOffer`: an offer's `Price`, `Gives` and `Limit`.
- `State.Bought(offer)`: how many of an offer the player ever bought.
- New functions projects use `Toaba.Functions` 0.7.0.
- Breaking: regenerate your game data code.

## 0.10.0

- Campaigns can have steps, such as a gift and then an offer for 3 days.
- Gifts show in `State` as they arrive.

## 0.9.3

- Campaigns that start to apply after a function call show right away.

## 0.9.2

- Internal cleanup.

## 0.9.1

- The editor finds a .NET SDK installed with mise.

## 0.9.0

- Campaigns can make instances live: `GameData` has them while they're live for the player.
- `LiveOps.Live<T>()`: the live instances and when each ends.
- `LiveOps.Claimable<T>()`: the instances that ended and can still be claimed.
- `ErrorCodes.NotLive`: a function refused an instance that isn't live.
- New functions projects use `Toaba.Functions` 0.6.0.

## 0.8.0

- Game data reads include what live campaigns change for the player.
- A campaign's start or end arrives as a game data update: `GameData.HasUpdate`, `UpdateDownloaded` and `ApplyAsync`.
- `GameData.LoadAsync` waits up to 3 seconds for what's live. Sign the player in before it.
- `GameData.UpdateAsync` also gets live campaigns, and `RequireSameGameData` checks them.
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
- Function calls read again only the state they changed.

## 0.4.0

- `Toaba.State.All`, `Find`, `TryFind` and `Get` read the player's records of player data templates.
- Records load and catch up with the state, and raise `Changed` as items and counters do.
- A reference in a record resolves in the game data in use.
- Breaking: regenerate your game data code; older code doesn't compile.

## 0.3.0

- `Counter.ExpireTime`: when the counter resets to 0.
- `Toaba.State` reads a counter as 0 once it has reset and raises `Changed` at that moment.

## 0.2.0

- `Toaba.GameData`: the game data of the player's channel, updated in the background.
- `Toaba.GameData.Channel` and `Bookmark`: where the loaded game data comes from.
- `Toaba.GameData.UpdateAsync`: gets the newest game data.
- `Toaba.Functions.CallAsync`: calls the app's functions, each call once even when the connection drops.
- `Toaba.Functions.CallAsync` with a route, such as `shop/{id}`, and its values.
- `Toaba.Functions.ResumeAsync`: gets the answers the game missed.
- `Toaba.State`: the player's items and counters, in memory and kept up to date.
- `ErrorCodes.InsufficientQuantity` and `StateNotLoaded`.
- `ErrorCodes.PlayerLimitReached` and `InvocationLimitReached`.
- **Tools → Toaba → Generate Functions Code** writes a method for each function.
- Generated game data code: typed reads with `All`, `Get`, `TryGet`, `Find` and `TryFind`.
- Ownable templates implement `IOwnable`, and counters are `PlayerCounter` properties.
- **Tools → Toaba → Generate Game Data Code** writes that code.
- `Toaba.Content`: downloads a bucket's tag to the device.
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

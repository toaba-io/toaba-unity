# Toaba for Unity

The Unity SDK for [Toaba](https://toaba.io), the platform for live games: player sign-in,
server time, game data, functions, the player's state, content downloads and Addressables. It requires Unity 6 or later.

## Install

In Unity, open **Window → Package Manager**, select **+ → Install package from git URL**, and enter:

```text
https://github.com/toaba-io/toaba-unity.git
```

Then open **Tools → Toaba → Settings** and enter your app's ID and publishable key from the
[dashboard](https://app.toaba.io).

## Documentation

[docs.toaba.io](https://docs.toaba.io/docs/engines/unity) covers setting up the SDK and each
feature.

## Development

`TestProject~` is a Unity project that loads the SDK from this folder. Run its tests with
**Window → General → Test Runner**, or without the Editor:

```sh
Unity -batchmode -nographics -projectPath TestProject~ -runTests -testPlatform EditMode \
  -testResults TestProject~/Logs/results.xml -logFile -
```

## License

Apache-2.0, see [LICENSE.md](LICENSE.md). It covers this SDK only and grants no right to use the
Toaba name or logo.

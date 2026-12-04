# neuro-symbolic-tractor

`nst` is the tractor an AI session rides. This tree is the rebuild, started from an empty commit.

## Rules for this repository

- C# only. No Python anywhere, not even one-off scripts.
- Settings live in one place, `Directory.Build.props`. Every project and every nst action reads them from there.
  `SettingsTests` fails when a setting is written a second time in another file.
- One test per behavior that no other test guards.
- One purpose per pull request, into `develop-v2`. Run the tests before opening it.

## Build and test

```sh
dotnet build nst.slnx -c Release
dotnet test --project tests/Nst.Tests -c Release
```

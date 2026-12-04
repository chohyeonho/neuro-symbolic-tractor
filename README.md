# neuro-symbolic-tractor

`nst` is the tractor an AI session rides. This tree is the rebuild, started from an empty commit.

## Rules for this repository

- C# only. No Python anywhere, not even one-off scripts.
- Settings live in one place, `Directory.Build.props`. Every project and every nst action reads them from there.
  `SettingsTests` fails when a setting is written a second time in another file.
- One test per behavior that no other test guards.
- One purpose per pull request, into `develop-v2`. Run the tests before opening it.

## Adding an action

An action is one method, and nothing else is written by hand:

```csharp
[NstAction("say", "print a word some times")]
public static int Say(TextWriter output, string word, int times = 2) { ... }
```

At build time the action generator (`src/Nst.Generators`) bakes every `[NstAction]` into `Nst.Actions`:
registration, argument parsing (`string` and `int`, a default makes an argument optional), usage, and the output cap.
Every call prints through the cap, the trusted limit `NstMaxOutputLines` in `Directory.Build.props`, so no action can print
more lines than it allows. The build refuses an action written wrong:

| Rule | Refuses |
| --- | --- |
| NST001 | a method that is not static, does not return `int`, or does not take a `TextWriter` first and then only `string` or `int` |
| NST002 | two actions with one name |
| NST003 | an action that writes to `Console` instead of its `TextWriter`, around the cap |
| NST004 | a build with no `NstMaxOutputLines` |

## Build and test

```sh
dotnet build nst.slnx -c Release
dotnet test --project tests/Nst.Tests -c Release
```

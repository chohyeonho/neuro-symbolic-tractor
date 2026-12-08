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
registration, argument parsing (`string` and `int`, a default makes an argument optional), usage (`nst --help`), the action
model as JSON (`nst actions --json`), and the output caps.
The caps are the trusted limits `NstMaxOutputLines` and `NstMaxOutputChars` in `Directory.Build.props`, enforced while the
call runs: the action's `TextWriter`, `Console.Out` and `Console.Error` share one budget of lines and characters, so no
action prints more than they allow, however it prints, short of opening the raw output stream itself.
The build refuses an action written wrong:

| Rule | Refuses |
| --- | --- |
| NST001 | a method that is not static, public or internal, and not generic in a type that is public or internal and not generic; that does not return `int`; or that does not take a `TextWriter` first and then only `string` or `int` passed by value |
| NST002 | two actions with one name, or an action named `actions` or `--help` |
| NST003 | an action that writes to `Console` in its own body instead of its `TextWriter` |
| NST004 | a build with no `NstMaxOutputLines` or no `NstMaxOutputChars` |
| NST005 | an action name that is not lower-case letters and digits in words joined by single dashes |

## Build and test

The build needs .NET SDK 10.0.404 or a later released 10.0 SDK; `global.json` refuses earlier and preview SDKs. 10.0.404 ships the .NET 10.0.15 runtime, whose security fixes a native program carries inside it.

```sh
dotnet build nst.slnx -c Release
dotnet test --project tests/Nst.Tests -c Release
```

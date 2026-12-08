# neuro-symbolic-tractor

`nst` is the tractor an AI session rides. This tree is the rebuild, started from an empty commit.

## Rules for this repository

- C# only. No Python anywhere, not even one-off scripts.
- Settings live in one place, `Directory.Build.props`. Every project and every nst action reads them from there.
  `SettingsTests` fails when a setting is written a second time in another file.
- One test per behavior that no other test guards.
- One purpose per pull request, into `develop-v2`. Run the tests before opening it.

## Herdr, the terminal layer

nst is the operator; [Herdr](https://github.com/herdrdev/herdr) is the terminal layer it drives. nst calls the Herdr CLI
directly and judges every call by its exit code and JSON result, never by what a terminal printed.

The version, the release address, the install folder and the SHA-256 of every release asset are pinned in
`Directory.Build.props`, with the date the pin was read. Herdr's own installer follows a release channel, so nst installs
the pin itself. It refuses a machine whose asset has no pinned SHA-256: an architecture other than x86-64 and Arm64, or
Windows on Arm64, for which the pinned release publishes no build.

```sh
dotnet run --project src/nst -c Release -- herdr-install
```

It downloads this machine's asset of the pinned release, refuses it unless its SHA-256 is the pinned one, and unpacks it
into the install folder under the version. Beside the exe it stamps the pinned SHA-256 and the exe's own, so an exe that
no longer matches, or a pin that changed, is downloaded and replaced on the next install. `herdr-session` then opens a
Herdr session with its own server, prints what its pane shows, and closes it.

## The agents' session

`nst up` opens an nst session in Herdr in the current folder and starts the agents in it: the first tab, `producer`, runs
the producer agent and the second tab, `consumer`, runs the consumer agent. Both run the program the machine file's
`AgentProgram` list names, quoted for each pane's shell so that every element arrives unchanged. It quotes for PowerShell,
cmd, fish and the POSIX shells, and refuses any other shell. An element Windows PowerShell or cmd would drop or change
(empty, holding a double quote, ending in a backslash, or a `%` or `!` in cmd) is refused. So is a control character, such
as a line break or an escape, in any shell: the line is typed into a terminal, which acts on it.

```sh
dotnet run --project src/nst -c Release -- up
```

It prints the session, the pane of each agent, and the command that attaches to the session. The session stays open:
attach to it with Herdr and open either tab to watch that agent or talk to it. Herdr answers once each line is queued, so
whether an agent started shows in its tab.

What to check in Herdr: run `nst up`, then the printed attach command. The nst session shows two tabs, `producer` and
`consumer`, and each shows its agent started in this folder.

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

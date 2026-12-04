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
the pin itself:

```sh
dotnet run --project src/nst -c Release -- herdr-install
```

It downloads this machine's asset of the pinned release, refuses it unless its SHA-256 is the pinned one, and unpacks it
into the install folder under the version. `herdr-session` then opens a Herdr session with its own server, prints what its
pane shows, and closes it.

A consumer works inside Herdr: `nst consumer` opens a Herdr session in the current folder, starts the program the machine
file's `SessionProgram` list names in its pane, and prints the session and pane as JSON. The session stays open for the
consumer; attach to it with Herdr to watch it.

## The guard

Agent sessions run in bypass mode, so every shell call they make passes `nst guard <command> [cwd]` first. It prints why
and fails when the call would do one of these, and passes it with exit code 0 otherwise:

- git that throws away work or rewrites shared history: `reset --hard`, `clean` (not a dry run), force pushes,
  `checkout`/`switch`/`restore` that discard changes, `stash drop`/`clear`, `branch -D`;
- deleting a path in the machine file's `ProtectedRepos` list, or any folder holding one;
- a commit whose message matches a pattern in the machine file's `AiCredit` list.

The machine file holds what only one machine knows, so this repository names none of it. A missing list refuses every
call it would judge: every delete without `ProtectedRepos`, every commit without `AiCredit`.

The guard reads the command text. It also judges the command handed to another shell (`bash -c`, `powershell -Command`,
`cmd /c`, `eval`) and the commands inside `$(...)` and backticks, and refuses `-EncodedCommand`, which it cannot read.
After `cd -` it no longer knows the folder, so it refuses a delete of a relative path. It matches `AiCredit` against the
commit message only (`-m`, `--message`), so a commit message kept in a file (`git commit -F`) or a script a shell runs
from a file is not checked. Any error while judging refuses the call and names the error.

## Adding an action

An action is one method, and nothing else is written by hand:

```csharp
[NstAction("say", "print a word some times")]
public static int Say(TextWriter output, string word, int times = 2) { ... }
```

At build time the action generator (`src/Nst.Generators`) bakes every `[NstAction]` into `Nst.Actions`:
registration, argument parsing (`string` and `int`, a default makes an argument optional), usage (`nst --help`), the action
model as JSON (`nst actions --json`), and the output cap.
Every call prints through the cap, the trusted limit `NstMaxOutputLines` in `Directory.Build.props`, so no action can print
more lines than it allows. The build refuses an action written wrong:

| Rule | Refuses |
| --- | --- |
| NST001 | a method that is not static, does not return `int`, or does not take a `TextWriter` first and then only `string` or `int` |
| NST002 | two actions with one name, or an action named `actions` or `--help` |
| NST003 | an action that writes to `Console` instead of its `TextWriter`, around the cap |
| NST004 | a build with no `NstMaxOutputLines` |

## Build and test

The build needs .NET SDK 10.0.404 or a later released 10.0 SDK; `global.json` refuses earlier and preview SDKs. 10.0.404 ships the .NET 10.0.15 runtime, whose security fixes a native program carries inside it.

```sh
dotnet build nst.slnx -c Release
dotnet test --project tests/Nst.Tests -c Release
```

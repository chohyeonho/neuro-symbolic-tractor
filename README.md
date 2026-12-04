# neuro-symbolic-tractor

`nst` is the tractor an AI session rides. This tree is the rebuild, started from an empty commit.

## Rules for this repository

- C# only. No Python anywhere, not even one-off scripts.
- Settings live in one place, `Directory.Build.props`. Every project and every nst action reads them from there.
  `SettingsTests` fails when a setting is written a second time in another file.
- One test per behavior that no other test guards.
- One purpose per pull request, into `develop-v2`. Run the tests before opening it.

## Run

```sh
dotnet publish src/nst -c Release -o out/nst
out/nst/nst session [arguments]
```

What only one machine knows lives in its machine file, outside this repository, at the path the `MachineFile` setting names.
It is a JSON object whose keys each hold a list of strings: `SessionProgram` (the agent session program to start),
`ProtectedRepos` (paths, `~` for the home folder) and `AiCredit` (patterns of AI co-author trailers and credit lines).

`nst session` starts the session program in the permission mode the `PermissionMode` setting names (bypass), passing every
other argument on, with `nst guard` as the PreToolUse hook of its Bash and PowerShell calls. The guard refuses:

- git that throws away work or rewrites shared history: `reset --hard`, `clean` (not a dry run), force pushes,
  `checkout`/`switch`/`restore` that discard changes, `stash drop`/`clear`, `branch -D`;
- deleting a path in `ProtectedRepos`, or any folder holding one;
- a commit whose message matches an `AiCredit` pattern.

A missing list refuses every call it would judge: every delete without `ProtectedRepos`, every commit without `AiCredit`.

A call the guard cannot read is refused. The guard reads the command text, so a commit message kept in a file (`git commit -F`)
is not checked.

## Build and test

```sh
dotnet build nst.slnx -c Release
dotnet test --project tests/Nst.Tests -c Release
```

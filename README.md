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
the pin itself, and refuses a machine whose asset has no pinned SHA-256 (the pinned release publishes no Windows Arm64 build):

```sh
dotnet run --project src/nst -c Release -- herdr-install
```

It downloads this machine's asset of the pinned release, refuses it unless its SHA-256 is the pinned one, and unpacks it
into the install folder under the version, with the SHA-256 of the exe beside it. An exe that no longer matches that
stamp is downloaded and replaced on the next install. `herdr-session` then opens a Herdr session with its own server, prints what its
pane shows, and closes it.

A consumer works inside Herdr: `nst consumer` opens a Herdr session in the current folder, sends the program the machine
file's `SessionProgram` list names to its pane, quoted for the pane's shell so that every element arrives unchanged, and
prints the session, the pane and the line it sent as JSON. An element Windows PowerShell or cmd would drop or change
(empty, holding a double quote, ending in a backslash, or a `%` in cmd) is refused. Herdr answers once the line is queued,
so whether the program started shows in the pane. The session stays open for the consumer; attach to it with Herdr to
watch it.

## The guard

`nst guard <command> [cwd]` judges a shell call before it runs. For now it is a command only: nothing in this repository
makes a session call it yet. It prints why and fails when the call would do one of these, and passes it with exit code 0
otherwise:

- git that throws away work or rewrites shared history: `reset --hard`, `clean` (not a dry run), force pushes,
  `checkout` of anything but a new branch (`git switch` changes branch), `switch`/`restore` that discard changes,
  `stash drop`/`clear`, `branch -D`;
- deleting a path in the machine file's `ProtectedRepos` list, or any folder holding one;
- a commit whose message matches a pattern in the machine file's `AiCredit` list.

The machine file holds what only one machine knows, so this repository names none of it. A missing list refuses every
call it would judge: every delete without `ProtectedRepos`, every commit without `AiCredit`.

The guard fails closed: it reads only plain commands joined by `;`, `&&`, `||`, `|` or new lines, in the form bash and
PowerShell read the same way, and refuses any call it does not fully read. Write a call as plain commands to get it judged.

- Refused unread: control flow (`if`, `for`, `while`, `case`, `function`, `!` and the like), groups and subshells
  (`( )`, `{ }`), substitutions (`$(...)`, backticks), here-docs and here-strings, typographic quotes, `$'...'`, a
  backslash before a space, quote, separator or line end, aliases, a shell nst does not know, and a program that runs a
  command from its arguments (`env`, `xargs`, `sudo` with options, `find -exec`, `Start-Process` and the like).
- It judges the command handed to another shell (`bash -c`, `powershell -Command` or its first word, `cmd /c` read as cmd
  reads it, `eval`, `Invoke-Expression`), and refuses `-EncodedCommand`, `-WorkingDirectory` and a shell that reads
  standard input.
- It judges every word as written and with bash's backslash escapes removed, and refuses a program or a delete target
  held in a variable. A word after `--` is a delete target even when it starts with a dash.
- A `cd` counts for the next command only when that command needs it to have worked (`&&`), and both folders count
  otherwise. After `cd -` the folder is unknown, so a delete of a relative path is refused.
- It matches `AiCredit` against the commit message as git assembles it from `-m`, `--message`, `-F` read in the folder
  `git -C` moves to, and `--trailer`. It refuses a message it cannot see: one from an editor (`-e`, or no `-m` or
  `-F`), another commit (`-C`, `--amend` without `-m`, `--fixup`), a variable, or a file it cannot read.
- Not checked: what git adds itself (a template or trailers set in git config, commit hooks), git aliases set in config,
  and a script a shell runs from a file.
- Any error while judging refuses the call and names the error.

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
| NST005 | an action name that is not lower-case letters and digits in words joined by single dashes |

## GPU

Work that runs in parallel runs on the GPU from the first skeleton on. `src/native/score.cu` is a CUDA kernel that scores
every row of features under every strategy at once; `Gpu.Score` reaches it through one P/Invoke call, and a failed CUDA
call fails the score with its CUDA error code. The build compiles the kernel with `nvcc` and copies the library next to
`nst`, so building needs the CUDA 12.6 toolkit and, on Windows, the Visual Studio MSVC toolset named in
`Directory.Build.props` (nvcc of CUDA 12.6 accepts the toolsets of Visual Studio 2017 to 2022 only).

Semantic search runs a small embedding model (multilingual-e5-small) on ONNX Runtime, on the GPU through DirectML when
it opens and on the CPU otherwise. An embedding model turns text into a vector and generates nothing, so nst still runs
no local generative model. The model and its tokenizer are pinned like Herdr, to a revision and a SHA-256 each:

```sh
dotnet run --project src/nst -c Release -- model-install
```

## Retrieval

The Consumer retrieves the knowledge a problem needs: keyword and relation features on the CPU, semantic cosines and the
score of every strategy on the GPU. A strategy is three weights (semantic, keyword, relation); the store keeps the one
every run starts from, with a record of every verified change.

Knowledge is written in Markdown, in `knowledge/knowledge.md`: under `# Knowledge`, one `## id` heading per piece with
its `Keywords:` and `Related:` lines and its text; under `# Problems`, one `- problem -> id, id` line per problem with the
ids that solve it. A run reads the baked JSON, never the Markdown, and `BakedTests` fails when the two drift apart:

```sh
dotnet run --project src/nst -c Release -- bake knowledge/knowledge.md knowledge/baked.json
dotnet run --project src/nst -c Release -- retrieve knowledge/baked.json "what language should a warning be in"
```

`retrieve` prints the ids of what it retrieved for the problem, under the stored strategy.

## The self-improvement loop

`nst improve knowledge/baked.json` runs the loop once on the baked knowledge. Its problems come in two sets: the
Producer improves on `# Problems`, and the Verifier measures a change on `# Held-out problems`, which the Producer never
sees, so a change is approved for solving problems it was not tuned on:

1. the Consumer retrieves knowledge for every problem under the stored strategy (keywords and relations on the CPU,
   semantic cosines and scores on the GPU) and counts what it solves;
2. the Producer scores every weight split on a grid (`ProducerGridStep`) in one GPU pass and proposes the ones that
   solve more problems;
3. the Verifier judges the best few (`CandidatesVerified`) on the held-out problems on its own (below), and the store
   records every verdict;
4. an approved strategy becomes the one every later run starts from.

`nst retrieve` then retrieves under the approved strategy. `LoopTests` runs the loop on the baked knowledge to an
approval, with a stand-in judge that agrees, so that Lean and the held-out regression gate decide.

## Verification and Article 0

Article 0: self-improvement cannot weaken the system that verifies it. A change may retune a strategy; it never touches
the criteria that approve changes. A candidate from the Producer is only strategy weights, and the Verifier judges it on
its own, apart from the Producer:

- Lean: `lean/Article0.lean` models the approval rule as `verify` and proves, for that model, that it never admits a
  change to the criteria and that an approved change keeps every solved problem, solves strictly more, and has the
  semantic judge's agreement. Lean proves nothing about the C# code itself. What ties them is a list of cases at the end
  of the file: Lean checks each, and `VerifierTests` runs `Verifier.Approve` on the same lines and expects the same
  answers. The criteria theorem has no C# case, since a C# candidate is three weights and cannot name a criterion. Its toolchain
  is pinned in `lean/lean-toolchain` (Lean v4.36.0, released 2026-11-16, the latest stable on 2026-12-04; install
  [elan](https://github.com/leanprover/elan)). The Verifier checks the proofs before every verdict and approves nothing
  while they fail or hold a `sorry`.
- C#: the regression gate runs the current strategy and the candidate on every held-out problem; a candidate that loses one
  solved problem, or solves no more, is refused.
- Jev: a web API that judges whether the knowledge the candidate newly retrieves fits each problem it newly solves. Its key
  comes from `JEV_API_KEY` or `~/.config/typesafe/api_key`; without a key or an answer, nothing is approved.

## Build and test

The build needs .NET SDK 10.0.404 or a later released 10.0 SDK; `global.json` refuses earlier and preview SDKs. 10.0.404 ships the .NET 10.0.15 runtime, whose security fixes a native program carries inside it.

```sh
dotnet build nst.slnx -c Release
dotnet test --project tests/Nst.Tests -c Release
```

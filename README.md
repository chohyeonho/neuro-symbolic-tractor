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

## The guard

Agent sessions run in bypass mode, so every shell call they make passes `nst guard <command> [cwd]` first. It prints why
and fails when the call would do one of these, and passes it with exit code 0 otherwise:

- git that throws away work or rewrites shared history: `reset --hard`, `clean` (not a dry run), force pushes,
  `checkout`/`switch`/`restore` that discard changes, `stash drop`/`clear`, `branch -D`;
- deleting a path in the machine file's `ProtectedRepos` list, or any folder holding one;
- a commit whose message matches a pattern in the machine file's `AiCredit` list.

The machine file holds what only one machine knows, so this repository names none of it. A missing list refuses every
call it would judge: every delete without `ProtectedRepos`, every commit without `AiCredit`. The guard reads the command
text, so a commit message kept in a file (`git commit -F`) is not checked.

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

## The self-improvement loop

`nst improve <baked.json>` runs the loop once on baked knowledge (`{"knowledge": [{id, text, keywords, related}],
"problems": [{text, relevant}]}`):

1. the Consumer retrieves knowledge for every problem under the stored strategy (keywords and relations on the CPU,
   semantic cosines and scores on the GPU) and counts what it solves;
2. the Producer scores every weight split on a grid in one GPU pass and proposes the ones that solve more;
3. the Verifier judges the best few on its own (below), and the store records every verdict;
4. an approved strategy becomes the one every later run starts from.

`nst solve <baked.json> <problem>` prints what the stored strategy retrieves for one problem.

## Verification and Article 0

Article 0: self-improvement cannot weaken the system that verifies it. A change may retune a strategy; it never touches
the criteria that approve changes. A candidate from the Producer is only strategy weights, and the Verifier judges it on
its own, apart from the Producer:

- Lean: `lean/Article0.lean` states the approval rule and proves that it never admits a change to the criteria, that an
  approved change keeps every solved problem, solves strictly more, and has the semantic judge's agreement. Its toolchain
  is pinned in `lean/lean-toolchain` (Lean v4.36.0, released 2026-11-16, the latest stable on 2026-12-04; install
  [elan](https://github.com/leanprover/elan)). The Verifier checks the proofs before every verdict and approves nothing
  while they fail or hold a `sorry`.
- C#: the regression gate runs the current strategy and the candidate on every known problem; a candidate that loses one
  solved problem, or solves no more, is refused.
- Jev: a web API that judges whether the knowledge the candidate newly retrieves fits each problem it newly solves. Its key
  comes from `JEV_API_KEY` or `~/.config/typesafe/api_key`; without a key or an answer, nothing is approved.

## Build and test

```sh
dotnet build nst.slnx -c Release
dotnet test --project tests/Nst.Tests -c Release
```

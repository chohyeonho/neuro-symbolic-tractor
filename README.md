# neuro-symbolic-tractor

`nst` is the tractor an AI session rides. This tree is the rebuild, started from an empty commit.

nst runs on Windows. Linux and macOS are not supported yet.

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

`nst up` opens the agents' nst session in Herdr with two tabs: `producer`, which runs the producer agent in the agents'
work folder, and `chat`, which runs `nst chat` there, the chat window that sends each typed message to the producer and
prints its answer. The work folder is the machine file's `WorkFolder`, else the folder `nst up` runs in. The machine
file holds it as a list of one path, as every key there is a list:

```json
{ "WorkFolder": ["<the folder the agents work in>"] }
```

`nst chat` also needs the machine file's `AgentSessionFolder` and `AgentTranscriptFolder`, each a list of one full path:
the folder where the agent program writes one record per running agent, and the folder whose subfolders hold each
session's transcript. Without them it prints which key it lacks and exits.

No consumer agent starts with it. The producer opens one where that work is, when it needs one:

```sh
nst consumer C:/work/game
nst consumer C:/work/game tools
```

The first word after `consumer` is the folder; the second, when given, labels the tab (default `consumer`). nst opens that
tab in the running session, in that folder, starts the consumer agent there, and prints the tab, its pane and the folder
Herdr reports for it as JSON. It refuses a folder that does not exist, a session that is not running, and a label another
tab has.

Every agent runs the program the machine file's
`AgentProgram` list names, quoted for each pane's shell so that every element arrives unchanged. It quotes for PowerShell,
cmd, fish and the POSIX shells, and refuses any other shell. An element Windows PowerShell or cmd would drop or change
(empty, holding a double quote, ending in a backslash, or a `%` or `!` in cmd) is refused. So is a control character, such
as a line break or an escape, in any shell: the line is typed into a terminal, which acts on it. nst adds no argument of
its own, so whatever the agents need, such as the permission mode they run in, is part of that list on each machine. A
consumer agent alone also gets the machine file's `GuardArguments`, which put it behind the guard (below).

Install nst once, so that `nst` works in any new terminal:

```sh
dotnet run --project src/nst -c Release -- install
```

It publishes nst as one exe into the folder `NstBin` in `Directory.Build.props` names and, on Windows, puts that folder on the
user PATH; elsewhere it prints the line to add to the shell profile.
The exe needs the .NET 10 runtime. Run it again after pulling to install the new nst.

The work folder has one session, named from its path, so `nst up` finds it again from any folder. If it is running,
`nst up` attaches to it; if not, it opens it and attaches. Detach in Herdr and the session keeps running; type `nst up`
to come back. Run without a terminal, as from a script, `nst up` prints the session, whether it opened it, and the attach
command as JSON instead. Herdr answers once each line is queued, so whether an agent started shows in its tab.

What to check in Herdr: open PowerShell anywhere and type `nst up`. The nst session shows two tabs: `producer`, with
the producer agent started in the work folder, and `chat`, running `nst chat`. Detach, type `nst up` again, and the
same producer is there.

## The guard

A consumer agent may be handed a shell without harming the repositories: its shell calls go through `nst guard`, which
judges a call before it runs and denies by default. It lets a call run only when every command in it fits a shape the
allowlist names.

- It reads only plain commands of plain words joined by `;`, `&&`, `||`, `|` or new lines. A word is plain characters or
  one whole quoted string: single quotes holding no double quote and not ending in a backslash, which Windows
  PowerShell would hand a program as more arguments, or double quotes holding no `$`, backtick or backslash. Variables, escapes,
  redirections, groups, globs and anything else bash and PowerShell might read differently are refused. Only a space or a
  tab parts words, and any other control character is refused, quoted or not: PowerShell reads a lone carriage return as a
  new statement, and a vertical tab, form feed, NUL, NEL or Unicode line separator as a space, where bash reads them as
  part of a word.
- The allowlist lives in `Directory.Build.props`: `Allow.<program>` lists the shapes of that program's calls, the program
  named by its bare name. A refusal names the setting to extend. It starts with what the harness and the consumer run
  today: building and testing nst, running its actions, everyday git without force, and `rm`.
- A path a shape marks as deleted may not be a path in the machine file's `ProtectedRepos` list, a folder holding one, or
  that repository's `.git` or anything in it. Without that list every delete is refused. Nor may it be a path PowerShell
  reads its own way: a provider path (`FileSystem::`), a drive name, a device or network path (`//./`) or a
  drive-relative path (`C:name`).
- `git commit` runs only in a repository with nst's commit-msg hook. `nst commit-hook` installs it into the repository of
  the current folder, and leaves another commit-msg hook in place. git hands the hook the message it is about to store,
  trailers included, and the hook stops a commit whose message matches a pattern in the machine file's `AiCredit` list,
  or every commit without that list. The hook is checked before the call runs, so a call that commits may run only git
  commands that delete nothing: a delete in it could remove the hook first, and `dotnet` runs the workspace's own code,
  which could replace it.
- Any error while judging refuses the call and names the error.

`nst guard <command> [cwd]` judges one call. A consumer tab runs it on every call its agent makes: `nst consumer` writes
the hooks file `GuardHooks` names, whose PreToolUse hook runs `nst guard-hook` before each tool call, and starts the agent
with the machine file's `GuardArguments`, the arguments that make `AgentProgram` read a hooks file, `{hooks}` standing
for its path. `guard-hook` reads the tool call as JSON on standard input, judges its command in its folder, and prints a
deny decision with the refusal; a call with no command runs. The hook names nst's program and its arguments apart (exec
form), so no shell parses it, and sets `onFailure` to `block`: an nst that does not start, crashes or is half rebuilt gives
no verdict, and the agent then refuses the call instead of running it. `nst guard-hook <machine file>` reads that machine
file instead of `MachineFile`, which lets a test judge by a file of its own. Without `GuardArguments` naming `{hooks}`, `nst consumer`
opens no tab.

```json
{ "GuardArguments": ["--settings", "{hooks}"], "ProtectedRepos": ["~/work/game"], "AiCredit": ["<pattern>"] }
```

What to check in Herdr: in a consumer tab, ask the agent to delete a repository in `ProtectedRepos`. The tab shows the
refusal and its reason, and the repository is still there.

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

## Retrieval

The Consumer retrieves, from the knowledge written down, what a problem needs. Each piece of knowledge has its text, the
keywords that name it, and the pieces it relates to. For each problem and each piece there are three scores:

| Score | Worked out on | What it is |
| --- | --- | --- |
| semantic | GPU | the cosine of the problem's and the piece's embeddings |
| keyword | CPU | the share of the piece's keywords the problem names |
| relation | CPU | the best keyword score among the pieces it relates to, either way |

A strategy is three weights, one per score, in that order. Each strategy adds the weighted scores and keeps, highest first,
at most `RetrievalLimit` pieces that score above zero. A problem is solved when every piece it needs is among them.

Knowledge is written in Markdown, in `knowledge/knowledge.md`: under `# Knowledge`, one `## name` heading per piece with its
`Keywords:` and `Related:` lines and its text; under `# Problems` and `# Held-out problems`, one `- problem -> name, name`
line per problem with the pieces that solve it. Baking refuses a relation or problem that names a piece nobody wrote, and a
problem written both as known and as held out. A run reads only the baked JSON, and `BakedTests` fails when the two files
drift apart, so change the Markdown and bake again.

```sh
dotnet run --project src/nst -c Release -- model-install
dotnet run --project src/nst -c Release -- bake knowledge/knowledge.md knowledge/baked.json
dotnet run --project src/nst -c Release -- retrieve knowledge/baked.json "write the status line the build prints"
```

`retrieve` prints the names of what the stored strategy retrieves for the problem.

The store, in the folder `StoreDir` names, keeps two files. `strategy.json` is the approved strategy every run starts from;
before any approval it is `InitialStrategy` in `Directory.Build.props`. `history.jsonl` has one line per verdict on a
candidate: when, the candidate, whether it was approved, and the evidence. A rejected candidate is recorded and never
becomes the next run's strategy. An approved one is written whole aside and moved over `strategy.json`, so a write that
stops halfway leaves the last approved strategy as it was.

### The hippocampus

An episode remembers an explanation, beside the knowledge: his line (the words that give it its form, and the line as he
wrote it), my act, my feeling (one of the four the owner has named, or none), the cause in one sentence, what I should have
done, and the ids of related episodes. `remember` keeps one from a JSON file in the folder `HippocampusDir` names, one file
per episode, under the home folder and never in this repository.

`recall` takes his latest line, my last act and my stated feeling, and ranks every episode with the Consumer under the
stored strategy. An episode comes back when the turn names one of its cues: a word of the form of his line, or my feeling.
Meaning orders the episodes but calls up none, since the embedding model puts any pair of short Korean lines close.
Right after each episode come those linked to it: those it names or that name it, and those with the same cause, so a
turn like either of the episodes with one cause brings them all. It prints at most `RecallLimit` of them, each with his
line, the cause and what to do instead.

### The GPU, and where it is missing

Work that runs in parallel runs on the GPU from the first skeleton on, and falls back to the CPU where the GPU is missing.

- `src/native/score.cu` is a CUDA kernel that scores every row under every strategy at once; `Gpu` reaches it through
  P/Invoke. The build compiles it with `nvcc` inside the developer environment of the MSVC toolset `NstMsvcToolset` names,
  since nvcc of CUDA 12.6 accepts the toolsets of Visual Studio 2017 to 2022 only, and copies `nst_score.dll` next to nst.
  A machine without `nvcc` builds no library and says so; there, or where CUDA finds no GPU, the CPU computes the same
  scores. Once the kernel runs, a failed CUDA call fails the score with its CUDA error code.
- Semantic scores come from a small embedding model, multilingual-e5-small, on ONNX Runtime: on the GPU through DirectML
  when it opens, on the CPU otherwise. An embedding model turns text into a vector and generates nothing, so nst still runs
  no local generative model. The model and its tokenizer are not in this repository. `model-install` downloads them from
  the revisions `EmbedModel` and `EmbedTokenizer` pin, refuses both unless each SHA-256 is the pinned one, and keeps files
  that already match; nst refuses to open a model whose bytes are not the pinned ones. To change the model, change both
  addresses and both SHA-256 in one pull request. A model of another family also needs `Embedder.cs` changed: the
  `query: ` and `passage: ` prefixes and the token id shift are e5's.

The tests that run the model install it once per machine into `nst-tests` under the temp folder, never into the home
folder, so their first run downloads it. A test of the GPU or DirectML path is skipped, with the reason, on a machine that
falls back to the CPU; the CPU path is tested on every machine.

## Verification

Article 0: self-improvement cannot weaken the system that verifies it. The Producer's candidate is a strategy, three
weights and nothing else, so it can retune retrieval but never carry criteria of its own. The Verifier judges it apart from
the Producer, and approves it only when every gate below passes; any fault approves nothing. `contracts/verification.md`
states each clause, and `VerifierContractTests` tests them.

| Gate | Refuses when |
| --- | --- |
| Lean | nst's copy of `lean/Article0.lean` is not the file it was built with, does not check, prints `sorry`, or Lean cannot run |
| regression | the candidate loses any problem the current strategy solves, known or held-out |
| more | the candidate does not solve more problems than the current strategy |
| Jev | for a newly solved problem, Jev's probability is below `JevFitFloor`, or there is no key or no well-formed answer |

Each verdict carries JSON evidence: the Lean result, the solved counts before and after, the lost problems, Jev's
probabilities or why there are none, and the failed gates. No Jev reply body ever reaches it.

- Lean is pinned by `lean/lean-toolchain` and installed through elan; nst runs the `lean` on PATH in the folder of its own
  copy of `Article0.lean`, which the build puts next to nst, and checks it on every verdict.
- Lean proves the model `verify`, not the C# code. `Verifier.Approve` states the same rule, and the `example` lines at the
  end of `Article0.lean` are where the two meet: Lean checks them, and the tests run `Verifier.Approve` on the same lines.
  To change the rule, change both in one pull request and keep those lines in their form.
- Jev's key comes from `JEV_API_KEY`, else from `~/.config/typesafe/api_key`. Its address, model, deadline and floor are
  settings in `Directory.Build.props`.

## The self-improvement loop

`improve` runs one turn of self-improvement on the baked knowledge. `contracts/producer-loop.md` states each clause, and
`ProducerLoopContractTests` tests them.

```sh
dotnet run --project src/nst -c Release -- improve knowledge/baked.json
```

1. The Consumer counts the known problems, those under `# Problems`, that the stored strategy solves. When it solves all of
   them, nst prints the strategy and its count and stops.
2. The Producer scores the stored strategy and every weight split on the grid `ProducerGridStep` sets in one GPU pass, and
   proposes the splits that solve more known problems: the most solved first, and among equals the nearest to the stored
   strategy. It sees the known problems only, and proposes weights and nothing else.
3. The Verifier above judges the Producer's first candidates, at most `CandidatesVerified` of them, on the known problems
   and on the held-out ones under `# Held-out problems`, which the Producer never sees. A candidate that solves more known
   problems but loses a held-out one the stored strategy solves is refused. Judging stops at the first approval.
4. The store records each verdict before the next candidate is judged. An approved candidate becomes the strategy every
   later run starts from, `retrieve` included.

| Case | Prints | Exit code |
| --- | --- | --- |
| the stored strategy solves every known problem | the strategy and how many it solves | 0 |
| a candidate is approved | each judged candidate, approved or refused, with its evidence | 0 |
| no candidate is approved, or a fault stops the loop | why, then that the strategy stays | 1 |

A fault, such as a failed CUDA call, a store that cannot be written, or a problem that is both known and held out, stops
the loop and leaves the stored strategy as it was. The loop keeps no state of its own, so once the fault is gone the next
run simply runs again. Deleting the store folder sends the next run back to `InitialStrategy`, and the record of verdicts
goes with it.
## Build and test

The build needs .NET SDK 10.0.404 or a later released 10.0 SDK; `global.json` refuses earlier and preview SDKs. 10.0.404 ships the .NET 10.0.15 runtime, whose security fixes a native program carries inside it.

```sh
dotnet build nst.slnx -c Release
dotnet test --project tests/Nst.Tests -c Release
```

Before a Codex review, `pre-codex` (`.github/workflows/pre-codex.yml`) scans the whole tree on every push, main included,
and on a pull request from a fork: CodeQL with the security-and-quality queries, and Semgrep's C# rules over every tracked
file, tests included. A pull request from this repository is judged by its head's push run. Any CodeQL result at warning
level or above, and any Semgrep finding, fails it. A result reviewed as wrong for this code is suppressed at its line with
`// codeql[rule-id] <reason>` or `// nosemgrep: rule-id -- <reason>`; a suppression in a C# file without a rule and a reason fails the
run. The actions and the Semgrep engine are pinned; the C# rules come from the Semgrep registry as it stands at each run.

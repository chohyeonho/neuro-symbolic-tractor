# neuro-symbolic-tractor

`nst` is the tractor an AI session rides. This tree is the rebuild, started from an empty commit.

nst runs on Windows. Linux and macOS are not supported yet.

## Rules for this repository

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
home repository, and `chat`, which runs `nst chat` there, the chat window that sends each typed message to the producer and
prints its answer. The home repository is the machine file's `Home`, else the folder `nst up` runs in. The machine
file holds it as a list of one path, as every key there is a list. `nst install` fills `Home` with the folder it runs in,
`Output` with a git-ignored `out` under Home, and `WorkRoots` with Home alone, and prints how to change each:

```json
{ "Home": ["<the home repository the agents start in>"] }
```

`nst chat` also needs the machine file's `AgentSessionFolder` and `AgentTranscriptFolder`, each a list of one full path:
the folder where each `nst agent` writes one record per running agent, and the folder whose subfolders hold each
session's transcript. Without them it prints which key it lacks and exits.

`nst install` and `nst up` first write into the machine file each key nst knows that the file lacks: `AgentSessionFolder`
and `AgentTranscriptFolder`. A key the file has is kept as it is.

`read`, `look` and `copy`'s source also take the places nst may only read: the user's home's `.codex/generated_images`,
where Codex saves the pictures its image_gen makes, and each folder the machine file's `ReadOnlyRoots` names, a list of
full paths (`"ReadOnlyRoots": ["<folder>"]`). `write`, `edit`, `move` (from and to), `copy`'s target and `download` refuse
them, even one under a work root.

`draft-request` refuses a PR body in a tmp folder, the home's `tmp` or any folder named `tmp` on its path, since the owner
reads it, and names the same file in the repository's reading place: the folder the machine file's `PrBodyFolders` line
for it gives, a list of `repository=folder` lines with the repository by its name or owner/name
(`"PrBodyFolders": ["<repository>=<folder>"]`), else `output/explanations` of the one wiki folder under the home's `.wiki`
whose name is the repository's with each `-` and `_` as a space, either case, else of the one folder right under
`.wiki` whose `_index.md` names it by a `repo:` line in its front matter, the lines between its first two `---` lines
(`repo: before-2026-jam` in `.wiki/게임잼/_index.md`), by name or owner/name, either case, quotes allowed. More than one
such folder is refused, naming them. With none, the refusal says to fill `PrBodyFolders` or put that `repo:` line there.

When that `_index.md`'s front matter also holds a line `pr: open-now`, `draft-request` waits on no tick: it opens the PR
at once, ready, into the base, and puts nothing in his decision list, which holds judgements only: the record
`develop에 합치는 PR: <title>`, `열어서 develop에 합친다` (taken) and `합치지 않는다(닫는다)`, each with the PR's link and the
body's wiki link, is kept inner, in `decisions-internal.md` and under `## 속 사정 결정` of the folder's order's result
document when there is one; its last line names the PR's number and address, for the merge. A `pr: open-now` line below the front matter counts for nothing, and a
repository without it waits on his tick, as before.

Each pane reads the machine file when it starts. `nst up` records the machine file a session started with, and when it finds
the session running with another one, or with one it never recorded, it says that every pane must restart and how to stop
the session. Without a terminal its JSON reply holds these as `wrote` and `restart`.

No consumer agent starts with it. The producer opens one where that work is, when it needs one:

```sh
nst consumer C:/work/game
nst consumer C:/work/game tools
```

The first word after `consumer` is the folder; the second, when given, labels the tab (default `consumer`). nst opens that
tab in the running session, in that folder, starts the consumer agent there, and prints the tab, its pane and the folder
Herdr reports for it as JSON. It refuses a folder that does not exist, a session that is not running, and a label another
tab has.

Every agent tab runs `nst agent`, quoted for each pane's shell so that every element arrives unchanged. It quotes for
PowerShell, cmd, fish and the POSIX shells, and refuses any other shell. An element Windows PowerShell or cmd would drop or
change (empty, holding a double quote, ending in a backslash, or a `%` or `!` in cmd) is refused. So is a control
character, such as a line break or an escape, in any shell: the line is typed into a terminal, which acts on it.

### nst is the harness

`nst agent` runs one agent session in its terminal. nst owns the loop and the only tools; the model is an engine with no
tool of its own. The engine is the program the machine file's `AgentProgram` names, started once per session. nst speaks
to it in JSON lines on its standard input and output:

- nst sends `{"system": prompt}` once, and the engine answers `{"ready": true, "tools": []}`. An engine that names any
  tool of its own is refused before the model hears anything.
- Then each `{"user": text}` gets one `{"reply": text}` or `{"error": why}`.

Which model answers, and how the engine logs in to it, is the engine program's business, outside this repository. The
tests use stand-in engines.

The system prompt starts with the owner's global line, read word for word from `~/.claude/CLAUDE.md` when the session
starts, then lists nst's actions as the tools, one line each, and `nst` itself, which runs nst with no arguments: a new
session's first act is that call. A line of a reply of the form
`TOOL {"action": ..., "args": [...], "input": ...}` is a tool call. nst runs each call and sends back
`RESULT <action> exit <code>` and the output. A reply with no `TOOL` line is the answer.

The tools are nst's own actions, run as `nst <action>`, and two more:

- `look <file>` hands the model a picture.
- `worker <folder> <task>` starts another engine with the same tools. A worker cannot start workers of its own.

A name that is not a tool, such as `grep` or `cat`, is answered with the nst tool that does the job, and any other with
the list of tools. git and dotnet are reached only through the repository actions (below).

Each session writes `<AgentSessionFolder>/<pid>.json` naming it, and a transcript under `AgentTranscriptFolder`, so that
`nst chat` and the handoff can follow it. In a Herdr pane it reports itself to Herdr, so that Herdr's `agent prompt`
reaches it. `nst agent-ask <folder> <question>` asks one question through the same harness, and prints each tool call and
the answer. `EngineMaxRounds` caps the tool rounds of one turn, and `EngineToolTimeoutMs` caps one tool call.
A round whose every call was a `unity-test` or `unity-recompile` that only waited in the check queue is not counted, at most `EngineWaitRounds` such rounds a turn, and a turn that reaches the limit gets one last turn with no tools, its answer going out under one line saying it was cut at the limit, or that line with its last words when the last turn gives nothing.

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

## Repository actions

The engine reaches git and dotnet only through actions that each take their own inputs, so it never writes a shell line
and nothing it writes is refused by its shape. Each runs in the current folder with no shell; the program and its flags are
fixed in `src/nst/RepoActions.cs`, and an input goes only where git or dotnet reads a value.

| Action | Runs |
| --- | --- |
| `status` | `git status` |
| `diff [from] [to] [names]` | `git diff`, the uncommitted change; with two refs, `git diff <from> <to> --`, and `--name-only` for the names only, so two commits are compared without reading git's own files |
| `merge-ref <ref...>` | `git merge --no-ff --no-edit <ref...>`: one merge commit with git's own message, whose parents are the branch and every ref; on a conflict the files show it, to fix and commit, or `merge-abort` |
| `merge-abort` | `git merge --abort` |
| `build [project]` | `dotnet build <file>`, where file is a project or solution file that git tracks in the current folder's repository: the one named, the one in the folder named, or the one in the current folder; any other file is refused in one line naming it and why, as is a build while a project, solution, `.props`, `.targets` or `.rsp` file of the repository is uncommitted or untracked (NuGet's own `obj/*.nuget.g.*` aside), while any file outside `bin/` and `obj/` of a project the build loads as an analyzer or a source generator (a `ProjectReference` with `OutputItemType` Analyzer or `ReferenceOutputAssembly` false, such as `src/Nst.Generators`, and the projects it references) is uncommitted or untracked, naming the files, or while a `Directory.Build` file sits above the repository, so a build runs only the build steps and the compiler code the repository has committed: commit first, then build |
| `test <project>` | `dotnet test` on a test project that git tracks in the current folder's repository, refused as `build` refuses, with TRX results written to a folder of its own; it prints how many passed, failed and were skipped and each failure's name and message, and ends 1 when any fails or none ran |
| `skim-deploy <branch>` | in the `~/.claude` main checkout (Claude Code's own folder, `CLAUDE_CONFIG_DIR` when set, read from the user's profile even under `nst test-home`): `git fetch origin`, refused when a file with an uncommitted change there changes on the branch too or a change is staged, any other uncommitted file, such as the logs tools write there, left as it is and named; then `origin/<branch>` goes into a worktree in the temp folder, skim is built in Release into its own `bin/out`, whose `skim.exe` the tests start, and the skim tests (`SkimTests`) run as `test` runs them; only when all pass, or every test that fails there fails on the checkout's own HEAD too (run the same way) or passes when run again there, so the branch breaks no test that held, `git merge --no-edit origin/<branch>` into its branch and `git push origin HEAD:refs/heads/<that branch>`; then, unless skim's stamp (`SkimStamp`) already names a commit holding HEAD's `tools/skim`, HEAD is built in a worktree and installed with the deployed `skim.exe deploy --from <that build> --commit <HEAD>`, the swap skim's watch makes when HEAD moves, so no watch need run, and the stamp it writes is printed as the outcome; a merge that conflicts is undone and its files named. The call fetches and reads `origin/<branch>`'s commit, then the rest runs in a detached nst process, outside the session's job where Windows allows, with each program it runs given `SkimDeployStepMs` and MSBuild node reuse and the compiler server off, so nothing of it outlives it holding the test folder; its record (step, end, exit code) and log are `skim-deploy/<branch>@<commit12>.json` and `.log` beside the machine file. A call that reaches its cap prints the output so far and returns, the run going on; the same call again reads it, and once it ended prints its output and exit code, for every later call too, until a new commit on the branch starts a new run. A call starts a run only under the folder's start lock and only while no run holds its run lock, so two calls never start two runs. Before a worktree is added, a test folder left at its place by an earlier run is cleared: `git worktree remove --force --force`, every read-only mark cleared and the folder deleted, any process whose program lies in it ended between tries, then `git worktree prune`; a folder that still cannot go is named with why in one line, in place of git's `already exists` |
| `commit <message> [paths...]` | `git add -A`, then `git commit -m <message>`: the message is stored as written, with no credit line added; with paths after the message, `git add -A -- <paths>`, then `git commit -m <message> --only -- <paths>`, so only those paths are committed and every other change stays as it was; each path is read literally, and one with no change is named and refuses the commit |
| `push <branch>` | `git push origin HEAD:refs/heads/<branch>`, never forced, so a detached HEAD makes the branch too |

Each prints the last lines of what the program said that fit the output caps, since a build or a push says how it ended last.

`nst commit-msg` passes every message. It stays only because a repository where an earlier nst installed its commit-msg
hook still calls it on every commit; no model calls it.

## The result of `unity-test`

The editor keeps one status file per project, `Temp/pipeline_test_status.json`, which names no mode, filter, kind or commit.
So `unity-test` ties a result to the run its call started: it keeps that run's mode, filter, kind, commit and start in
`Temp/nst_test_run.json`, takes a `test run` the editor answered with success as started, and reads a finished status only
when it was written after the request and neither it nor the request file names another mode, filter or kind. Nothing leans
on what the editor's pipeline package does with the status file when it takes a run: it may delete it at once or leave the
earlier run's until the new run ends, and either way the earlier run's result is never read. An editor that gives no answer
to `test run`, or answers success false, is said so in one line and the call ends 1 at once. While no status written after
the request has come, the call waits as on a running test; a run that outlasts one call is resumed only by a call with the
same mode, filter, kind and commit, and when the editor wrote no result within 30 minutes of the run's start, the call ends 1
with one line saying the editor took the run and wrote no result. The result line names the commit, when the run started and
how many tests ran under the filter and kind:

```
EditMode on C:\work\game\editor at 7723ad6, run started 2026-12-19 04:31:07: 22 tests run under TestName TailGatherTests, 22 passed, 0 failed, 0 skipped, 0 inconclusive (completed)
```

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
`Keywords:` and `Related:` lines and its text; under `# Problems`, one `- problem -> name, name` line per problem with the
pieces that solve it. Baking refuses a relation or problem that names a piece nobody wrote. A run reads only the baked JSON,
and `BakedTests` fails when the two files drift apart, so change the Markdown and bake again.

```sh
dotnet run --project src/nst -c Release -- model-install
dotnet run --project src/nst -c Release -- bake knowledge/knowledge.md knowledge/baked.json
dotnet run --project src/nst -c Release -- retrieve knowledge/baked.json "write the status line the build prints"
```

`retrieve` prints the names of what the stored strategy retrieves for the problem.

The store, in the folder `StoreDir` names, keeps one file. `history.jsonl` has one line per verdict on a candidate: when,
the candidate, whether it was approved, and the evidence. The candidate of the last approved line is the strategy every
run starts from; before any approval it is `InitialStrategy` in `Directory.Build.props`. A rejected candidate is recorded
and never becomes the next run's strategy. A verdict is one append, so an approval whose line is not written does not
become the strategy either. A strategy is three weights, or it cannot be made, recorded or read back.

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

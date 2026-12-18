# Contract: the handoff

The owner asks for work in the chat window (contracts/chat-window.md). The producer agent hands that work to a consumer
agent. The chat shows only the owner and the producer: the consumer's answer goes into the producer's input, and the
producer tells the owner in its own words.

## Scope

The owner writes in plain words; the chat window has no command of its own for work. The producer agent reads the
message and, when it decides a consumer should do the work, makes a work order by running `nst order <folder> <purpose> <fixes> <done> [--research]`
in its own pane, adding `--research` when the consumer only researches and changes nothing: fixes holds one fix per line, the place it changes then what changes there, and nst writes the task from
the three inputs as a Purpose line, a `- ` line per fix and a When done line. The action checks the folder and the task's
length, journals it, prints its id and its result document as JSON and returns at once.

nst names each order's result document itself, `<Home>/tmp/orders/<session>/<id>_result.md`, unique per session and order
id, makes its folder, and ends the task with a `Result document:` line giving that path, so no consumer writes over another
order's result, as two producers numbering result documents by hand from the same clock once did. A result path the
producer writes in fixes or done is not needed, and when given nst still uses its own: the task's last line tells the
consumer to write there and not at a path written above. The order is done only once its consumer tells the producer that
path; a turn that ends having told none, or another, sends the consumer back naming it. `nst order-status` prints that path,
and says when it is not written yet. An order journaled before nst named one keeps the earlier check, any existing result
document's path told.

The handoff, which runs in the chat tab's process beside the chat window, drives every journaled order: it opens a
consumer tab for the order, hands the task to the consumer agent there, reads the consumer's transcript, and prints
lines for the order in its pane. In `nst chat` that pane is the order log, a file beside the order journal, never the
chat; an order that failed is also typed as one line into the producer's input. The consumer's transcript is the JSONL record the agent writes for each session,
as for the producer. Like the chat window, the handoff never reads a pane's screen. Every order, and how far it got, is
kept in the order journal, a JSON file next to the chat journal. A handoff that stops, for any reason, picks up from that
journal when it starts again.

Sessions do not talk to each other; between them goes only a finished work report: one line, typed into the other's
input through Herdr the way the handoff types the task, with `nst tell <tab> <line>`, which takes a line only when it is
the full path of an existing result document and refuses any other text. A consumer tab runs `nst agent consumer`, whose
prompt asks it to send its result document's path to the producer with `nst tell producer` when it is done; nst refuses
neither the end of its turn nor the text it leaves in its own tab. The producer looks an order up itself with `nst order-status <id>`, which
prints the order's state, its consumer tab, and its result or why it failed, from the order journal. On a repository's own checkout each order gets a
new worktree, and a worktree the producer names is kept, with never two working sessions in one. When an order is done
and no open order works in its folder, nst closes its consumer tab and the empty shell tabs on its worktree, and removes
the worktree with `git worktree remove` once it holds no uncommitted change, leaving its branch; one that holds work
stays, one line says why, and its result document gets a `## 남은 worktree` section naming the worktree and what stays in
it. A repository's consumer main tab never closes. No worker is kept idle and no folder is kept as an empty slot; the
`Idle` and `Slot` marks an older nst wrote are read only from older journals and cleared, with their workers cleared away
the same way, on the first order that ends. `nst order-cancel <id> <reason>`
stops an order's work: an order out with a consumer has its consumer tab closed, and the claude in it with it, before the
journal marks it cancelled, and stays as it was when the tab cannot be closed. It prints, and keeps for `nst order-status`, what
that consumer committed since it was handed the order, on which branch, and which commits are already on origin, so the
producer knows what to take back; nst reverts nothing. The handoff then removes the cancelled order's worktree as a done
order's, under the same checks. An order out with a repository's consumer main is never cancelled by closing the main
while another order stands on it: the main is sent a cancel notice, headed `order [id] is cancelled`, whether the order is
the one it works on or one that waits behind it, since a waiting order's line may already be in the main's session; it is
queued as any line and reaches the main at its next turn. The main skips each cancelled or done order line a turn takes,
not only the first.

A consumer checks a change to orders end to end in a test home, never in the real session: `nst test-home <folder> <action> [args...]`
runs the action with folder as the user's home, its machine file a copy of this machine's with Home set to folder, and
passes on every arg after the action as given, any number, so `nst test-home <folder> order <folder> <purpose> <fixes> <done> <decided> [--research]`
journals the order in the test home's own order journal and decision list, and the real session's journal gets nothing.

A consumer can do only what nst's actions allow, so no action runs a command of the consumer's choosing. MSBuild runs
whatever a project file, or a file it imports, says, such as an `Exec` task, so `nst build [project]` builds only a project or
solution file that git tracks in the current folder's repository: the one named, the one in the folder named, or the one in
the current folder. It refuses any other file, a build while a project, solution, `.props`, `.targets` or `.rsp` file of the
repository is uncommitted or untracked (NuGet's own `obj/*.nuget.g.props` and `.targets` aside), and a `Directory.Build`
or `Directory.Packages` file above the repository, each in one line naming the file and why. The compiler also runs code
during a build: a project loaded as an analyzer or a source generator, a `ProjectReference` with `OutputItemType` Analyzer
or `ReferenceOutputAssembly` false, such as `src/Nst.Generators` for nst, and every project it references in turn. So build
also refuses while any file of such a project, outside its `bin/` and `obj/`, is uncommitted or untracked, naming the files;
a consumer that changes a generator commits first and then builds, as with project files. A check that needs a live run
goes through the action made for it, such as `nst test-home` for orders, never through a project file of its own. A check
that needs a live Claude Code, such as whether a folder's settings deny grep or bring the owner's lines into a tool's result,
runs `nst engine-check <folder> <prompt> [model]`: it starts Claude Code once, non-interactive, in a test home, a folder under
one, or a scratch folder under Home's `tmp`, refusing any other, with the variables and denied rules nst gives every Claude
Code it starts, Claude Code's shell and file tools (Bash, Read, Edit, Write, Glob, Grep), the folder's project and local settings, and a permission mode that reads and edits
files only inside the folder and refuses a Bash call no setting allows; the model is haiku when not given, else sonnet or
opus; it prints the exit code and the full output, stream events included, and ends a run past `EngineCheckTimeoutMs`,
printing its output so far.

`nst test <project>` runs `dotnet test` on a test project that git tracks in the current folder's repository, refusing any
other file and any uncommitted MSBuild file as `nst build` does, and prints how many tests passed, failed and were skipped and
each failure's name and message, ending 1 when any fails or none ran. A consumer that fixed skim deploys it with
`nst skim-deploy <branch>`, since the `~/.claude` main checkout, whose HEAD skim is deployed from, is outside its folder.
It refuses when a file with an uncommitted change in that checkout changes on the branch too, or a change is staged there,
leaving any other uncommitted file, such as the logs tools write there all day, as it is. It runs the skim tests on
`origin/<branch>` in a worktree of their own, with skim built into its `bin/out`, and only when they all pass, or every test
failing there fails on the checkout's own HEAD too or passes when run again, so the branch breaks no test that held, merges
`origin/<branch>` into the checkout's branch and pushes it. Then, unless skim's stamp already holds that HEAD, it builds HEAD
and installs it with the deployed skim's own `deploy --from <build> --commit <HEAD>`, the swap skim's watch makes, so no
watch need run, and prints the stamp. A merge that conflicts is undone and its files are named, and nothing is deployed.

The clauses below describe the handoff through these parts:

| Part | What it is |
|---|---|
| `WorkOrder` | one checked order: its folder, its task, and whether its consumer only researches |
| `OrderJournal` | the JSON file holding every order and its state |
| `IConsumerTabs` | the agents' session as the handoff sees it: opening, finding and closing consumer tabs |
| `IConsumerLink` | one consumer agent: whether it runs, sending it the task, reading its transcript |
| `IChatPane` | the chat pane, as in the chat window contract |

`Handoff` joins them. Each call of `Handoff.Step()` moves every open order as far as it can go. Its limits
(`HandoffLimits`) are settings in `Directory.Build.props`:

| Limit | What it caps |
|---|---|
| `OrderTaskMax` | the longest task |
| `ConsumerMax` | how many orders may be out with consumers at once |
| `OrderHandTries` | how many times the handoff tries to hand one order |
| `OrderResultMs` | how long a consumer has, from the moment it was handed the task, to finish |
| `ChatDeliveryMs` | how long a failed send is looked for in the consumer's transcript (C12); the chat window's setting |

The consumer tab of order K is labeled `consumer-K`. Its agent runs behind the guard: `IConsumerTabs.Open` starts it as
`nst consumer` does, with the guard's hooks file, and opens no tab without the guard. A research order's consumer runs
`nst agent research`, a consumer whose engine is the machine file's `SonnetProgram`; every other runs `nst agent consumer`
on `AgentProgram`. The journal keeps `research` on the order, so `consumer-reopen` and a restart by `nst up` bring it back
on the same engine.

In the consumer's transcript, the task is the `user` entry holding its text. The result is the first `assistant` entry
after the task that ends the consumer's turn having sent the producer, with `tell`, the full path of an existing result
document, which the record keeps beside the result. A turn ending before the task was taken, such as a fresh session's opening,
is none of the order's. A turn that ends without that path is not the result: nst sends the consumer back to write its
result document and prints an `nst: order K:` line saying so, which reaches the producer's input; after OrderHandTries
such returns the order is Failed and its tab closed. The tell itself is what ends the order: the record keeps the path as
soon as a look sees it, so a mark moved past the tell, as by a guard line after it, or a restart of the handoff never loses
it, and an order whose consumer told its path is Done, never Failed. It is Done at the end of the turn that told it, with
that turn's last words as the result; or, when the consumer keeps working instead, at its next message, its exit or the end
of `OrderResultMs`, with a result line saying so, and its worker is then cleared away as any done order's is. The owner is asked nothing; the producer reads the consumer's tab
itself with `nst consumer-tab <id>`, the last lines Herdr shows there, at most TabReadLines and within the output caps. A tool call the guard denied is an entry with role `denied`, whose text is
the guard's reason.

The handoff prints five kinds of line in its pane:

| Line | When |
|---|---|
| `order [K]: handed to consumer-K in <folder>` | the task reached the consumer |
| `order [K]: waits: <reason>` | no consumer is free for the order |
| `guard [K]: <reason>` | the guard refused a command of the order's consumer |
| `consumer [K]:`, then the result's text, then an empty line | the order's result |
| `nst: order K: <reason>` | the order failed; this ends it |

A reason that involves no order is one line starting `nst:`. The handoff prints nothing else.

An order's state in the journal is one of:

| State | Meaning |
|---|---|
| Queued | journaled, not tried yet |
| Handing | a try is under way: the tab may be open and the task may have been sent |
| Handed | the task is in the consumer's transcript |
| Done | the result came; it is kept |
| Failed | the order ended without a result; the reason is kept |

Done and Failed end the order. Queued, Handing and Handed are open. Beside its state, a record keeps how many tries were
made, the transcript position read so far, when the task was handed, when the try's send failed, and whether its handed
line, its waits line and its end line were printed.

## Supported environment

- **C1** The handoff runs on Windows only. On any other system, `Handoff.Unsupported()` returns the reason, `nst order`
  prints it and exits 1, and nothing is journaled. On Windows it returns null.

## Input grammar

- **C2** A work order is `nst order <folder> <task>`, two arguments. `WorkOrder.Parse` checks them, and
  `OrderJournal.Add` journals the order as Queued and gives it the next id, one more than the highest id in the journal.
  The order is journaled before any tab opens for it. Each try is journaled as Handing, with the try counted, before
  the tab opens.
- **C3** The folder is a fully qualified path to a folder that exists, such as `C:\work\repo`. It is kept as its full
  path without a trailing separator. A relative path, a path that does not exist, a file, or a path holding a control
  character is refused. The reason names the folder, and nothing is journaled.
- **C4** The task is any text that is not blank, of up to `OrderTaskMax` UTF-16 code units. A CR LF in it becomes LF.
  A tab and LF are kept. Any other C0 or C1 control character, DEL, or a lone surrogate refuses the order. The reason
  names the first one as U+XXXX, and nothing is journaled. A blank task, or a longer one, is refused the same way; the
  reason for a long one names its length and the limit.
- **C5** The lines. Each line the handoff prints has the form in the table above, with the order's id as K, and ends in
  LF. The folder is printed as journaled.

## Edge values

- **C6** No consumer is free. While `ConsumerMax` orders are Handing or Handed, a Queued order is not tried. It prints
  one waits line, the first time it waits, and stays Queued. Orders leave the queue in id order as consumers come free.
  A Done order's tab closes with its worktree's empty shell tabs, as the Scope says, and does not count.
- **C7** The agents' session is gone, which shows as `SessionGone` from any tab or consumer call. The handoff prints one
  `nst:` line that names `nst up` and no order, and stops; `Step` returns false. No order changes state for it, and no try
  is spent: an order whose try it cut short goes back to the state it had before that try. The next start resumes them
  by C16.
- **C8** Two orders at once.
  - Two `nst order` calls at the same moment, even from two processes, get two distinct ids, and the journal keeps both.
  - Two Queued orders with consumers free are both handed, each to its own tab.
  - Every line carries its order's id. Results print in the order they arrive, not in id order, and each prints once.
- **C9** An order naming a protected repository, one the machine file's `ProtectedRepos` lists, or a folder inside one,
  is taken and handed like any other. Its consumer runs behind the guard, which refuses any command that would delete
  the repository; that refusal reaches the chat by C15.
- **C10** A consumer that never finishes. `OrderResultMs` counts from the moment the order was handed, and that moment is
  journaled. A consumer that keeps writing to its transcript without ending its turn gets no more time for it. A
  restarted handoff keeps the journaled moment, so a restart gives no more time either. When the time is up, C14 holds.
- **C11** Korean text. A task in Korean or emoji reaches the consumer exactly as given. A folder whose name is Korean is
  taken, and printed as journaled. A result or a guard reason in Korean or emoji prints exactly as the transcript holds
  it. In a result or a reason, every control character except LF and tab prints as its U+XXXX escape, so no consumer can
  drive the chat pane's terminal.

## Failure and recovery

- **C12** The consumer tab fails to open, or the task cannot be sent.
  - `IConsumerTabs.Open` refuses with an InvalidOperationException and leaves no tab open. The handoff closes the label
    once more, and the try is spent.
  - A send that fails may still have been queued. The handoff reads the consumer's transcript for up to `ChatDeliveryMs`,
    as the chat window does (its C11): if the task shows, the order is Handed and the task is not sent again. Otherwise
    the handoff closes the tab, and the try is spent. The moment the send failed is journaled, so the wait holds up no
    other order and a restart gives it no more time; while it runs, the task is not sent again.
  - A spent try prints nothing. The next `Step` tries again, in a fresh tab of the same label.
  - After `OrderHandTries` spent tries, the order is Failed. One failure line names the tries and the last reason. No
    consumer tab of the order stays open, and no consumer ever got its task.
- **C13** The consumer exits mid-work, which shows as `Running()` false or as its tab no longer found. The handoff reads
  the transcript once more. If the result is there, or the consumer had told its result document before it exited, the
  order is Done and the result prints. Otherwise the order is Failed, one failure line says the consumer exited before its result, and its tab is closed. The order is not handed
  again, since the consumer may have changed the folder. The other orders go on.
- **C14** The result never comes. When `OrderResultMs` has passed since the order was handed, the handoff closes the
  consumer's tab, and the order is Failed; a consumer that told its result document and is still working is Done instead,
  and its worker is cleared away as any done order's is. A failure line names the order and the limit in milliseconds. A result written after that never prints.
- **C14a** The consumer's tab is followed through the record its agent wrote under its own process id. A record is taken only
  when that process runs and started no later than the record was written, so the record a closed tab's agent left behind
  never names the next tab whose shell or agent Windows gave the same id: the handoff reads the transcript of the agent it
  sent the task to.
- **C15** The guard refuses a command. For each `denied` entry in the consumer's transcript, the handoff prints one guard
  line with the guard's reason. The refusal does not end the order: the consumer goes on, and the order ends by its
  result, its exit or its time. A refusal prints once, even across restarts.
- **C16** The producer, or the handoff, restarts while work is out. The order journal holds every order from before its
  first try until it ends. Each change replaces the file whole, so a crash leaves the old file or the new one and never
  half of one. A new handoff over the journal resumes every open order in id order:
  - a Queued order is tried as usual;
  - a Handing order whose tab is open and whose transcript holds the task is Handed, and the task is not sent again;
  - a Handing order whose tab is open without the task gets the task sent, within the same try;
  - a Handing order with no tab open is tried again, as one more try;
  - a Handed order is read on from the journaled transcript position, and its time runs from the journaled moment;
  - an ended order whose end line was not printed prints it.

  A line already printed is not printed again. When the chat pane closes, which shows as an `IOException` from a write,
  the handoff stops; `Step` returns false, and the line it was writing prints whole at the next start. The producer
  agent's own restart touches no order, since orders live in the journal and not in the producer.

## Properties

- **C17** One handed line, one end line. Across any mix of the failures above and any number of restarts, every order
  whose task reached a consumer gets exactly one handed line, and an order whose task never reached one gets none. Every
  order that ends gets exactly one end line: its result or its failure, never both. The one exception is a crash between
  writing a line and journaling it, which prints that line again at the next start.
- **C18** A guard refusal reaches the chat with its reason. The guard line holds the guard's reason as the guard wrote
  it, escaped only by C11.
- **C19** No order is lost across a restart. After any failure and the next start, every order `nst order` accepted is in
  the journal with its folder and task unchanged. It is either ended (Done with its result, or Failed with a reason) or
  still open, and none has vanished.

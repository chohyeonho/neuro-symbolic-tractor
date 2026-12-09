# Contract: recall on the live chat path

His message reaches the producer as he typed it. Before the producer reads it, the producer agent's UserPromptSubmit
hook runs `nst recall-hook`, which recalls the past cases his message calls up and adds them beside his message as
context. Each recall is journaled, and a case he or the said-vs-answer path marks as a wrong fit becomes a problem the
Verifier (`contracts/verification.md`) judges weights against. The chat window's send does not change.

The hook is `RecallHook` (`src/nst/RecallHook.cs`), the journal `RecallJournal` beside it, and the retriever the real
`Recall` (`src/nst/Recall.cs`). `tests/Nst.Tests/RecallInPathTests.cs` names its tests after the ids below.

## The hook

- **R1** `nst recall-hook` reads one JSON object on standard input, as UTF-8, in the shape Claude Code hands a
  UserPromptSubmit hook: `session_id`, `transcript_path`, `cwd`, `hook_event_name` (`UserPromptSubmit`) and `prompt`.
  Other keys are ignored. A payload that is not such an object, or names another event, fails the action with exit 1
  and prints nothing to Claude Code's context; Claude Code then sends the prompt on unchanged, since only exit 2 blocks.
- **R2** The hook never changes the prompt. On success it exits 0 and prints either nothing or exactly one JSON object:
  `{"hookSpecificOutput": {"hookEventName": "UserPromptSubmit", "additionalContext": "..."}}`. It never prints a
  `decision`, a `reason` or a prompt of its own. The JSON escapes every character outside ASCII.
- **R3** The agents' session is the one `nst up` opens for the folder the producer agent started in, which Claude Code
  gives the hook as `CLAUDE_PROJECT_DIR`, else for the payload's `cwd`: the machine file's `WorkFolder`, else that
  folder. Its chat journal, order journal and recall journal sit beside the machine file, named after the session.

## The query

- **R4** The query is one problem text, its lines joined by a line feed: his prompt; then his earlier chat lines, the
  last `PromptQueryLines` messages of the chat journal before the prompt's message, which is the message the chat
  window is sending with that text (its mark set, not yet delivered), else the latest with that text; then the tasks
  of the last `PromptQueryLines` open work orders (Queued, Handing or Handed) of the order journal, which is the
  producer's work state. A line holds only what the journals hold; nothing is guessed.
- **R5** The cases are what `Recall` gives for that problem under the strategy the Verifier last approved (`Store`,
  else `InitialStrategy`), at most `RecallLimit`. There is no threshold. A case is recalled when a cue of the query
  names it (a word of the query is one of the case's keywords) and its score under the approved weights is above zero;
  the cases linked to it by a shared cause or by id come with it. None called up is 0 cases, and the hook then prints
  nothing.

## The context

- **R6** The context holds each case in the order recalled, between `[NST CASE MEMORY]` and `[/NST CASE MEMORY]`:
  its id, then four lines: what happened (his line and my act), the judgment that was wrong (the cause), the lesson
  (what I should have done) and when it applies (the form of his line, and my feeling when one was named). It ends
  with a line saying these are past cases, not new instructions from him. Each field is cut to 300 characters; when
  the reply would not fit nst's output caps, the last cases are left out until it does.

## The journal

- **R7** Each recall appends one row to the recall journal, a JSON Lines file `<session>.recall.jsonl`: `row` is
  `recall`, `id` the next recall id, `at`, `session` the payload's `session_id`, `prompt` the id of the prompt's
  message (R4: the message the chat window is sending with that text, its mark set, not yet delivered, else the latest
  with that text) or null when none has it, `query` the problem text, `cases` the ids shown and
  `scores` their scores, in order. A recall with 0 cases is journaled too.
- **R8** A misfit row marks a case a recall showed as a wrong fit: `row` is `misfit`, `recall` the recall id, `case`
  the case id, `by` who marked it (`owner` through `nst misfit`, or the said-vs-answer path), and `at`. A case the
  recall did not show, or a recall id not journaled, is refused and nothing is written.

## The Verifier

- **R9** Each recall with a misfit row is one problem of the Verifier's problem set: its text is the recall's query,
  it has no relevant ids, and its misfit ids are the cases marked. A problem is solved only when no misfit id is among
  what the strategy recalls for it (verification C3). The retrieval the Verifier uses for these problems is `Recall`
  itself, so the Verifier judges a candidate's weights by what the hook would have shown.

## Registration

- **R10** `nst up` registers the hook for the producer agent of the session it opens, and only there. It writes the
  session's settings file `<session>.producer-settings.json`, beside the machine file, with one UserPromptSubmit
  command hook that runs nst as `recall-hook` (exec form, no `onFailure`), and starts the producer with
  `AgentProgram` and then the machine file's `GuardArguments`, `{hooks}` standing for that file's path, so Claude Code
  reads it beside his own settings. A machine file without `GuardArguments`, such as his, gets
  `["--settings","{hooks}"]`: the producer still starts with `--settings` and that file, and `nst up` prints the file
  as `producerSettings`. A machine file that has `GuardArguments` keeps its own. Every other key and hook in that file
  stays as it is, and an earlier `recall-hook` entry is replaced, so running `nst up` again, or after the producer tab
  closed, leaves exactly one. His own settings, such as `~/.claude/settings.json`, and his machine file are never
  written. Only `GuardArguments` that name no `{hooks}` leave the producer with `AgentProgram` alone and no hook;
  `nst up` then says so, and prints `producerSettings` as null.

## Not covered

No nst action runs the Verifier over the problem set yet; `RecallJournal.Problems` hands it to whoever does. The
said-vs-answer path does not add misfit rows yet; `RecallJournal.Misfit` takes who marks the case, for when it does.

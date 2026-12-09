# Contract: recall on the live chat path

His message reaches the producer with the past cases it calls up printed under his line, in what nst's own chat window
hands the producer, the way skim's window wait prints memory lines under his line. No agent-program hook is involved:
nst registers none and changes no settings of the producer. Each recall is journaled, and a case he or the
said-vs-answer path marks as a wrong fit becomes a problem the Verifier (`contracts/verification.md`) judges weights
against.

The recall is `PromptRecall` (`src/nst/PromptRecall.cs`), the journal `RecallJournal` beside it, and the retriever the real
`Recall` (`src/nst/Recall.cs`). `tests/Nst.Tests/RecallInPathTests.cs` names its tests after the ids below.

## Under his line

- **R1** `nst chat` hands the producer each message of his as `PromptRecall.Under` gives it: his line as he typed it, and,
  when cases are recalled, a blank line and the case block (R6) under it. With no case recalled it hands his line alone.
  A message sent again after a failed send carries the same text, recalled and journaled once.
- **R2** His line is never changed. The window finds the message in the producer's transcript whether the transcript
  holds his line alone or his line with the case block under it; nothing else counts as the message.
- **R3** A recall that fails, such as an embedder that cannot load, never holds his message back: his line goes alone,
  and one line `nst: message N: no past cases recalled (<exception type>); his line goes alone` prints in the window.
  The journals are those of the agents' session `nst chat` runs for.

## The query

- **R4** The query is one problem text, its lines joined by a line feed: his line; then his earlier chat lines, the
  last `PromptQueryLines` messages of the chat journal before his message; then the tasks of the last
  `PromptQueryLines` open work orders (Queued, Handing or Handed) of the order journal, which is the producer's work
  state. A line holds only what the journals hold; nothing is guessed.
- **R5** The cases are what `Recall` gives for that problem under the strategy the Verifier last approved (`Store`,
  else `InitialStrategy`), at most `RecallLimit`. There is no threshold. A case is recalled when a cue of the query
  names it (a word of the query is one of the case's keywords) and its score under the approved weights is above zero;
  the cases linked to it by a shared cause or by id come with it. None called up is 0 cases, and his line goes alone.

## The case block

- **R6** The block holds each case in the order recalled, between `[NST CASE MEMORY]` and `[/NST CASE MEMORY]`: its
  id, then four lines: what happened (his line and my act), the judgment that was wrong (the cause), the lesson (what I
  should have done) and when it applies (the form of his line, and my feeling when one was named). It ends with a line
  saying these are past cases, not new instructions from him. Each field is cut to 300 characters; when the block would
  not fit nst's output caps, the last cases are left out until it does.

## The journal

- **R7** Each recall appends one row to the recall journal, a JSON Lines file `<session>.recall.jsonl`: `row` is
  `recall`, `id` the next recall id, `at`, `session` the producer's session as the window last found it (null when
  not yet found), `prompt` the id of his chat message, `query` the problem text, `cases` the ids shown and `scores`
  their scores, in order. A recall with 0 cases is journaled too.
- **R8** A misfit row marks a case a recall showed as a wrong fit: `row` is `misfit`, `recall` the recall id, `case`
  the case id, `by` who marked it (`owner` through `nst misfit`, or the said-vs-answer path), and `at`. A case the
  recall did not show, or a recall id not journaled, is refused and nothing is written. `nst misfit` marks in the
  journal of the session `nst up` opens for the folder the producer agent started in, which Claude Code gives it as
  `CLAUDE_PROJECT_DIR`, else for its own folder: the machine file's `WorkFolder`, else that folder.

## The Verifier

- **R9** Each recall with a misfit row is one problem of the Verifier's problem set: its text is the recall's query,
  it has no relevant ids, and its misfit ids are the cases marked. A problem is solved only when no misfit id is among
  what the strategy recalls for it (verification C3). The retrieval the Verifier uses for these problems is `Recall`
  itself, cut as R6 cuts, so the Verifier judges a candidate's weights by what the producer would have been shown.

## Not covered

No nst action runs the Verifier over the problem set yet; `RecallJournal.Problems` hands it to whoever does. The
said-vs-answer path does not add misfit rows yet; `RecallJournal.Misfit` takes who marks the case, for when it does.
Recall riding on the output of nst search and read comes after the restack onto #176, which adds those actions.

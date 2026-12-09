# Producer loop contract

One turn of self-improvement. The Consumer counts what the stored strategy solves, the Producer proposes weights that solve
more, the Verifier judges the best few apart from the Producer on problems the Producer never saw, and the store records
every verdict and keeps what passed as the start of the next run.

The Producer is `src/nst/Producer.cs`; the loop and `nst improve` are `src/nst/Loop.cs`. The Verifier is the one
`contracts/verification.md` states. Each clause below has an id, and `tests/Nst.Tests/ProducerLoopContractTests.cs` names
its tests after these ids. The tests drive the loop through a fake `IRetrieval` and a fake `ICandidateJudge`, and the real
Verifier through fakes of `IJevTransport` and `ILeanRunner`; no test reaches the network.

## Environment

- **C1** nst runs the loop on Windows only. The Producer scores through `IRetrieval`, which the Consumer implements; the
  Consumer scores on the GPU through `Gpu`, and on the CPU when the CUDA library is missing or CUDA finds no GPU. The
  Producer proposes the same candidates on either.
- **C2** Two settings in `Directory.Build.props` drive the loop: `ProducerGridStep`, the step of the grid of weight splits,
  and `CandidatesVerified`, how many of the Producer's candidates one loop may judge at most. `nst improve` reads both at
  run time; no other file writes their values.

## Input grammar

- **C3** `nst improve <baked>` reads one baked knowledge file. `knowledge/knowledge.md` holds the known problems under
  `# Problems` and the held-out problems under `# Held-out problems`, one `- problem -> id, id` line each in both. Baking
  writes them as the `problems` and `heldOut` arrays of the JSON. A baked file with no `heldOut` key has no held-out
  problems. A held-out problem that names an id nobody wrote is refused as a known one is. The knowledge the repository
  ships holds at least one held-out problem.
- **C4** The grid of a step `s` with `n = 1/s` is every split of 1 into `Strategy.Width` weights that are each `i/n` for a
  whole `i` from 0 to `n`, as the float nearest to `i/n`. It holds `(n+1)(n+2)/2` strategies, ordered by the semantic
  weight and then the keyword weight, both ascending. `Producer.Grid(step)` returns it.
- **C5** The candidate count is a whole number of at least 1. A `Loop` built with less throws
  `ArgumentOutOfRangeException`.

## Edge values

- **C6** The current strategy solves every known problem, zero problems included: the loop prints the strategy and its
  count, and returns 0. It calls neither the Producer nor the judge, and the store is unchanged.
- **C7** No grid strategy solves more known problems than the current one: the Producer proposes nothing, the judge is never
  called, nothing is recorded, and the loop prints `no candidate passed verification; the strategy stays` and returns 1.
- **C8** Ties: candidates that solve as many known problems are ordered by their distance to the current strategy, the sum
  of the absolute differences of their weights, nearest first. Among candidates that solve as many, a tier starts at the
  nearest distance not yet in a tier and holds every distance within 1e-6 of that start; tiers go nearest first, and grid
  order holds within a tier.
- **C9** A step that is NaN, not above 0, above 1, or whose `1/s` is not within 1e-4 of a whole number does not divide 1.
  `Producer.Grid`, the Producer and the Loop each throw `ArgumentOutOfRangeException` for it, before any scoring. Through
  `nst improve`, that throw is exit code 1 with its message, and the store is untouched.
- **C10** Zero held-out problems: the loop still runs. The judge gets an empty held-out list, an approval is kept as any
  other, and the output says there are no held-out problems.
- **C11** A text that is both a known and a held-out problem, compared ordinally after trimming, is an overlap. Baking
  throws `FormatException` with `a problem is both known and held out: <text>`. A loop given such a baked file prints that
  line, scores nothing, judges nothing, records nothing, and returns 1.

## Failure and recovery

In every case below, `Loop.Run` returns 1 and does not throw, prints why it stopped and that the strategy stays, and leaves
the strategy the store holds as it was. The loop keeps no state between runs, so the next run, once the fault is gone,
proceeds with no restart and no reset.

- **C12** The GPU fails mid-scoring: the retrieval throws while the loop counts, while the Producer scores, or while the
  Verifier scores a candidate. The output names the fault. A fault while counting or proposing judges and records nothing;
  a fault while the Verifier scores records that candidate as refused with its evidence, and no later candidate is judged.
  A failed CUDA call is not retried on the CPU.
- **C13** The Verifier refuses every candidate: each judged candidate is recorded as refused with its evidence, and the
  output ends with `no candidate passed verification; the strategy stays`.
- **C14** The store write fails. Recording a verdict that cannot be written stops the loop at once: no later candidate is
  judged. When the approved strategy or its record cannot be written, the store keeps neither: the history does not hold
  that verdict and the strategy stays the last one approved.
- **C15** The process dies between a verdict and its record: the store holds neither that verdict nor its strategy, and
  never half a strategy, since the store writes an approved strategy aside and moves it over the active one. A file a dead
  process left aside changes nothing. The next run starts from the last approved strategy and judges again. A judge that
  throws, which the Verifier never does, stops the loop as a death would.

## Properties

- **C16** The Producer only proposes weights, never criteria. It is built from an `IRetrieval` and a step and nothing else;
  it holds no Verifier, judge, store, Lean or fit floor. Every candidate is a grid strategy, and the judge gets the
  criteria from its own constructor only.
- **C17** The Producer never sees held-out problems. `Producer.Propose` takes the known problems alone, and in a loop no call
  to the retrieval that is not the judge's holds a held-out problem. The judge gets the known and the held-out problems.
- **C18** The Producer scores the current strategy and the whole grid in one call to the retrieval, one GPU pass, and
  proposes only grid strategies that solve more known problems than the current one, the most solved first.
- **C19** At most `CandidatesVerified` candidates are judged, in the Producer's order, and judging stops at the first
  approval.
- **C20** Every verdict is recorded: each judged candidate gets one record, in order, with the approval and the evidence the
  judge gave, before the next candidate is judged.
- **C21** An approved strategy is the next run's start: once the loop returns 0 on an approval, the store's strategy is that
  candidate, the next loop counts and judges against it, and `nst retrieve` retrieves with it.
- **C22** A failed loop leaves the strategy unchanged: whenever `Loop.Run` returns 1, the store's strategy is the one it
  started from.
- **C23** `nst improve` has three exits:

  | Case | Prints | Exit code |
  | --- | --- | --- |
  | the current strategy solves every known problem | the strategy and how many it solves | 0 |
  | a candidate is approved | each judged candidate, approved or refused, with its evidence | 0 |
  | no candidate is approved, or a fault stops the loop | why, then that the strategy stays | 1 |

- **C24** `nst improve` judges through the Verifier of `contracts/verification.md`, wrapped as `VerifierJudge`, over the
  Consumer, with Jev, the Lean runner and the fit floor from the settings. So a candidate that solves more known problems
  is refused when it loses a held-out problem the current strategy solves.

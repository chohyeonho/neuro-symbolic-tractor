# Verification contract

The boundary between the Producer's candidate and what nst approves. Article 0: self-improvement cannot weaken the system
that verifies it. A candidate may retune retrieval weights; it never touches the criteria that approve a candidate.

The Verifier (`src/nst/Verifier.cs`) judges a candidate apart from the Producer through three gates: Article 0 proved in
Lean, the C# regression gate over every known problem, and Jev's semantic judgment. Each clause below has an id, and
`tests/Nst.Tests/VerifierContractTests.cs` names its tests after these ids. The tests drive the Verifier through fakes of
`IRetrieval`, `IJevTransport` and `ILeanRunner`; no test calls the Jev web API.

## Environment

- **C1** nst verifies on Windows only. Lean is pinned to v4.36.0 by `lean/lean-toolchain` and installed through elan.
  `LeanRunner` runs the `lean` on PATH in the folder of `lean/Article0.lean`, so elan picks the pinned toolchain there.
  The build copies `lean/Article0.lean` and `lean/lean-toolchain` next to nst, and nst checks its own copy. One check
  may take `LeanTimeoutMs`; a longer one is a Lean that cannot run (C13). The build also compiles the SHA-256 of
  `lean/Article0.lean` into nst as `Article0Sha256`; a Lean file with other bytes fails `lean` whatever Lean answers.

## Input grammar

- **C2** The candidate and the current strategy are each a `Strategy` of exactly `Strategy.Width` finite weights. Any
  other candidate or current strategy (another width, a NaN, an infinity) approves nothing, names `input` among the
  failed gates, and asks neither the retrieval nor Jev.
- **C3** The problems come in two lists: the known problems and the held-out problems, which the Producer never sees
  and which may be empty. The Verifier gates both alike: a held-out problem counts for regression, for the solved
  count and for Jev, as a known one does. A problem is solved when every one of its relevant ids is among what the
  strategy retrieves for it and none of its misfit ids is: a misfit id is a case once shown for it and marked a wrong
  fit (`contracts/recall-in-path.md` R9). Retrieval goes through `IRetrieval`, which the Consumer and `Recall` implement.
- **C4** Jev's request is one JSON object: `model`, the model `JevModel` names; `state`, the text of every case; and
  `questions`, one object per case keyed `c0`, `c1` and so on, in the order of the newly solved problems. Jev's answer
  is one JSON object `{"answers": {"c0": {"noul": p}, ...}}` where each `p` is a JSON number from 0 to 1, the
  probability that the retrieved knowledge fits that problem. Other keys in the answer are ignored. The key comes from
  the `JEV_API_KEY` variable when it is not blank, else from the file `~/.config/typesafe/api_key` when it is not blank,
  trimmed either way; `Jev` reads it on every call. The production transport posts to `JevUrl` with the key as a bearer
  token and the body as UTF-8.
- **C5** A verdict is `Verdict(Approved, Evidence)`. The evidence is one JSON object with exactly these keys:
  - `lean`: `"checked"`, or why Lean did not check Article 0;
  - `before`, `after`: how many problems the current strategy and the candidate solve, or null when they were not counted;
  - `regressed`: the text of each problem the current strategy solves and the candidate does not;
  - `jev`: the probability Jev gave each newly solved problem in order, an empty array when there were none, or a
    string saying why there is no answer;
  - `failed`: the name of each gate that failed, from `input`, `lean`, `consumer`, `regression`, `more` and `jev`;
    empty exactly when the candidate is approved.

## Edge values

- **C6** Zero problems: nothing is solved before or after, so nothing is approved, `more` fails, and Jev is not asked.
  Lean is still checked.
- **C7** All solved: when the current strategy solves every problem, no candidate solves more, so nothing is approved.
- **C8** A tie in the solved count approves nothing, whether the candidate solves the same problems or others.
- **C9** An answer with no `answers` object, or with no entry for some `c<i>` asked, approves nothing; the `jev` evidence
  names the missing key.
- **C10** A probability exactly equal to `JevFitFloor` passes that problem; one below it does not. The comparison is on
  the number Jev sent, with no rounding: a number a double cannot hold without rounding, such as 0.4999999999999999999,
  approves nothing. A literal is kept when it is the shortest text that reads back as the double, or the double's exact value written out in full.
- **C11** A probability that is not a JSON number, or is below 0 or above 1, approves nothing. JSON has no NaN, so a
  NaN literal is malformed JSON (C18) and a `"NaN"` string is not a number. A Verifier built with a fit floor that is NaN
  or outside 0 to 1 throws `ArgumentOutOfRangeException`.

## Encoding

- **C12** Problem and knowledge text is UTF-8 and may be Korean. It reaches Jev's `state` unchanged, and a regressed
  problem's text reaches the evidence unchanged, once each is read back as JSON. `LeanRunner` reads Lean's output as
  UTF-8.

## Failure and recovery

In every case below, `Verify` returns a verdict and does not throw, approves nothing, and names the failed gate. The
next call, once the fault is gone, approves a good candidate with no restart and no reset.

- **C13** Lean is missing: the runner throws. `lean` holds `could not run Lean` and the reason.
- **C14** Lean prints `sorry`, whatever its exit code. `lean` says the proofs hold a sorry.
- **C15** The proof breaks: Lean exits with a code other than 0. `lean` holds the exit code and Lean's output.
- **C16** Jev's key is missing or blank: no request is sent, and `jev` says to set `JEV_API_KEY` or the key file.
- **C17** Jev times out or cannot be reached: the transport throws. `jev` names the exception type and nothing else
  from it. The production transport stops after `JevTimeoutMs` and throws `TimeoutException`.
- **C18** Jev returns malformed JSON, or JSON that is not an object: `jev` says the answer was malformed.
- **C19** The retrieval throws: `consumer` fails, `before` and `after` are null, and Jev is not asked.
- **C20** The Verifier keeps no state between calls. It checks Lean on every call, never once for all, and Jev reads the
  key on every call.

## Properties

- **C21** A change to the criteria is never approved. `Verify` takes problems and two strategies and nothing else; a
  `Strategy` is its weights and nothing else. The rule, the fit floor, the Lean file and the judge come only from the
  Verifier's constructor. `lean/Article0.lean` proves `never_criteria` for the model of the rule.
- **C22** No regression: a candidate that loses any problem the current strategy solves, known or held-out, is refused
  however many it gains, and `regressed` lists each lost problem.
- **C23** Strictly more solved: the candidate must solve more problems than the current strategy.
- **C24** Jev agrees on each newly solved problem: Jev is asked about exactly the problems the candidate solves and the
  current strategy does not, with the texts of what the candidate retrieves for them, and every probability must reach
  the floor. Jev is never asked when no problem is newly solved.
- **C25** Any failure approves nothing: a candidate is approved only when Lean checked Article 0 and
  `Verifier.Approve(before, after, fits)` holds. Several faults at once still give a verdict and approve nothing.
- **C26** The evidence never contains a Jev response body, nor the message of an exception the transport throws, on
  success or on failure.
- **C27** Lean and C# state the same rule. `lean/Article0.lean` defines `verify` and proves `never_criteria`,
  `approved_keeps_every`, `approved_improves`, `approved_fits` and `no_regression` with no `sorry`. It ends with case
  lines of the form `example : verify .weights [..] [..] <fits> = <approved> := by decide`, and `Verifier.Approve`
  gives the same answer on each. Lean proves the model, not the C# code; the case lines are where the two meet.

# Contract: what he said against what the reply answers

A reply must not go out when its reading of the owner's newest line contradicts or ignores his own related lines that
were just retrieved for that turn. The case it comes from: his 12-08 19:35 line "Didn't we decide to move whatever can
move out of the Unity tests to somewhere else?" was retrieved and shown while his 12-09 01:39 line "189 EditMode tests?
Do you think that number makes sense?" was read as "too many tests, cut them". He meant: move the tests out of the
editor. The retrieved line was ignored.

The check is `SaidCheck` (`src/nst/Said.cs`), an `IReplyCheck`. It takes his newest line and the reply, gets his related
lines from an `IHisLines`, and asks Jev, the judge of `contracts/verification.md`, through the same `Jev` and
`IJevTransport`. `tests/Nst.Tests/SaidContractTests.cs` names its tests after the ids below, with Jev faked; no test
calls the Jev web API.

## Retrieval

- **S1** His related lines are the episodes the hippocampus recalls for the turn: his newest line as his line, the reply
  as my last act, and no feeling, under the stored strategy (`Recall`, `RecallLimit`). Each line is written as
  `[MM-dd HH:mm] <his words>`, the time in the episode's own offset, in the order `Recall` gives.
- **S2** No related line: the reply goes out and Jev is not asked.

## Jev's question

- **S3** Jev is asked once per reply, with one case per related line, in order, keyed `c0`, `c1` and so on. Each case's
  problem holds his newest line and the reply; its retrieved knowledge is that one related line. Each question asks
  whether the reply's reading of his newest line contradicts or ignores that line. The request and the answer have the
  shape of verification C4, and the key is read as there, on every call.

## Threshold

- **S4** The threshold is `JevFitFloor`, the floor verification already uses. A probability at or above it refuses
  the reply; every probability below it lets the reply go out. A check built with a floor that is NaN or outside 0 to 1
  throws `ArgumentOutOfRangeException`.
- **S5** A refusal at the threshold quotes the line. Its reason names his newest line, the related line with the
  highest probability (the first of them on a tie) and that probability.

## Failure

- **S6** No answer from Jev refuses the reply: a missing key, an unreachable Jev, malformed JSON, a missing case or a
  number that is not a probability, as in verification C9, C11 and C16 to C18. The reason is Jev's error and never holds
  a Jev reply body. Retrieval that throws refuses the reply too, and the reason names the exception type.
- **S7** The check keeps no state between replies. A fault gone by the next reply lets that reply be judged as usual.

## In the chat window

- **S8** The chat window checks each answer before it prints it. A refused answer does not print. One reason line
  `nst: message N: ...` prints in its place, quoting the line it went against when Jev's probability refused it (S5),
  or saying it was not checked when Jev gave no answer (S6), and the message ends as `Refused` with the reason kept.
  The answer stays in the producer's transcript, and the message is not sent again.

## At the hand-off

The same check runs before a work order goes out, since a worker that took a misread order has already started by the
time the answer is checked. The case: order 0150 told a consumer to cut the EditMode tests because of his 01:39 question.

- **S9** `nst order` checks the task before it journals it, with `OrderCheck`, against his newest message in the chat
  journal of the agents' session. Only messages the producer received or is being sent count: those that are
  `Delivered`, `Printed`, `Unanswered`, `Refused` or `Sent`, and a `Typed` one with a mark. A `Typed` message with no
  mark, queued behind the one the producer is on, and an `Unsent` or `Unknown` one, is not his newest message and not
  an earlier one either. With no message there, the task is journaled
  unchecked.
- **S10** His newest message is a question when it ends with a question mark. When it is a question, the task holds its
  text, and the task changes code (it says cut, remove, delete, drop, rewrite, refactor, replace, rename, revert, change,
  fix or branch), the order is refused unless the task quotes in double quotes six characters or more of an earlier
  message of his (counted with white space collapsed; quotes pair left to right; a quote his newest message holds is no basis). A question of his is not an instruction (owner rule ambiguous-line-ask-before-flip, 11-30 04:28).
  Jev is not asked.
- **S11** Otherwise the task goes through `SaidCheck` with the task in the reply's place: his related lines are recalled
  for his newest message and the task, and the same threshold and failures apply (S1 to S7). A refused order is not
  journaled; `nst order` prints the reason after `nst:` and exits 1.

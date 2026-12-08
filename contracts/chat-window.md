# Contract: the chat window

The owner writes in the chat pane inside the agents' Herdr session. Each message reaches the producer agent, and the
producer's answer prints in the same pane.

## Scope

`nst up` opens a third tab, `chat`, beside `producer`. The tab runs `nst chat`, which is the chat window. The window reads
what the owner types and sends each message to the producer agent's pane. It then reads the producer's answer from the
producer's transcript, which is the JSONL record the agent writes for each session. It never reads the answer from the
producer pane's screen. Every message, and how far it got, is kept in a journal, a JSON file next to the machine file.
A window that stops, for any reason, picks up from that journal when it starts again.

The clauses below describe the window through four parts:

| Part | What it is |
|---|---|
| `ChatInput` | turns typed lines into messages |
| `IChatPane` | the pane: lines in, text out; `ChatConsole` is the real one, over the console's streams |
| `IProducerLink` | the producer: whether it runs, sending one message, reading its transcript |
| `ChatJournal` | the JSON file holding every accepted message and its state |

`ChatWindow` joins the four parts. Its limits (`ChatLimits`) are settings in `Directory.Build.props`:

| Limit | What it caps |
|---|---|
| `ChatMessageMax` | the longest message |
| `ChatDeliveryMs` | how long to wait for a sent message to show in the transcript |
| `ChatAnswerMs` | how long to wait for an answer |
| `ChatSendTries` | how many sends one message gets |

The window prints two kinds of output:

- **An answer** prints as a line `producer [N]:`, then the answer's text, then an empty line. N is the message's id.
- **A reason** is one line that starts `nst: message N:`, or `nst:` when no message is involved.

The window prints nothing else. The owner's own typing is echoed by the terminal.

A message's state in the journal is one of:

| State | Meaning |
|---|---|
| Typed | journaled, not sent yet |
| Sent | herdr accepted the send |
| Delivered | the message is in the transcript |
| Printed | its answer was printed whole |
| Unanswered | the producer stopped after it was delivered; the reason is kept |
| Unsent | every send failed; the reason is kept |

The last three end the message. Typed, Sent and Delivered are open.

## Supported environment

- **C1** The window runs on Windows only. On any other system, `ChatWindow.Unsupported()` returns the reason, `nst chat`
  prints it and exits 1, and nothing is sent. On Windows it returns null.

## Input grammar

- **C2** One typed line, ended by Enter, is one message. The line end (CR LF or LF) is not part of the message. Every other
  character, including leading and trailing spaces, is kept as typed.
- **C3** A line whose last character is one backslash continues the message. The backslash is dropped, and a line break
  (LF) is kept in its place. A line ending in two backslashes ends the message with a single backslash. A message of
  several lines goes to the producer in one send, with its line breaks inside.
- **C4** A message that is empty or holds only spaces, tabs and line breaks is blank. It is not sent, not journaled and
  not numbered, and nothing is printed for it.

## Edge values

- **C5** A message of up to `ChatMessageMax` UTF-16 code units is sent whole. A longer one is refused. The reason names
  its length and the limit, nothing is sent, and it takes no id. The limit keeps the herdr call that carries a message
  under the 32767 characters of a Windows command line. An answer of any length prints whole.
- **C6** Korean and emoji pass unchanged. The producer receives the exact text typed, and an answer in Korean or emoji
  prints exactly as the transcript holds it. A surrogate pair counts as two code units, and nothing splits one.
- **C7** Control characters:
  - A tab in a message is kept.
  - Any other C0 or C1 control character, or DEL, refuses the message. Escape is one of them. The reason names the
    first one as U+XXXX, and nothing is sent.
  - A lone surrogate, which is text that is not valid Unicode, refuses the message the same way.
  - In an answer, every control character except LF and tab prints as its U+XXXX escape. So no answer can drive the
    pane's terminal.
- **C8** The producer is not running. An accepted message is journaled as Typed, and one reason line says it waits. The
  window sends it once the producer runs. Messages typed meanwhile queue behind it in order. When input ends while a
  message still waits, the window stops after `ChatAnswerMs`, and the message stays Typed for the next start.
- **C9** The Herdr session is gone, which shows as `SessionGone` from any producer call. The window prints a reason
  naming `nst up` and stops. Every open message stays in the journal in the state it reached. The next start resumes
  them by C15.

## Encoding

- **C10** The chat pane reads and writes UTF-8 without a byte order mark, whatever the console's code page.
  `ChatConsole` decodes input strictly. When a line holds bytes that are not UTF-8, that line is refused with a reason
  and the bytes are never replaced. The lines around it are read as usual.

## Failure and recovery

- **C11** The send fails. One reason line names the message and herdr's failure. A send that failed may still have been
  queued, so before trying again the window waits up to `ChatDeliveryMs` for the message in the transcript. If it shows
  up there, it is Delivered and is not sent again. Otherwise it is sent again. After `ChatSendTries` failed sends, the
  window waits once more. If the message still is not there, it becomes Unsent, with a reason line.
- **C12** No answer arrives within `ChatAnswerMs`. One reason line names the message and the wait. The message stays
  Delivered, and the window moves on to the next one. An answer that arrives later still prints, under its own id, while
  the window runs or at its next start.
- **C13** The pane closes mid-answer, which shows as an `IOException` from a write. The window stops, and the message
  stays Delivered. The next start prints the whole answer from the transcript once. It does not send the message again.
- **C14** The producer crashes, which shows as not running.
  - If it stops after a message was delivered and before that message's answer, the message becomes Unanswered with
    the reason, and the reason prints. The message is not sent again, since the producer already took it.
  - If it stops before the message reached the transcript, the message waits as in C8, then follows C11.
  - If it comes back in another session after the message was delivered, the message becomes Unanswered with the
    reason that the producer's session changed, and the reason prints. It is not sent again, and it holds no later
    message. The window tells sessions apart by the session id it keeps with each message's mark (C15).
- **C15** The journal and recovery. The journal holds every accepted message, from before it is sent until it ends.
  Each change replaces the file whole, so a crash leaves the old file or the new one and never half of one. At start,
  the window resumes every open message in id order before it reads input. A message's mark is a position in the
  transcript of one producer session, so the journal keeps that session's id with the mark:
  - a Typed or Sent message is looked for in the transcript and sent only when it is not there. When its mark is in
    another session than the running producer's, it takes a new mark in the running session first;
  - a Delivered message waits for its answer. When its mark is in another session than the running producer's, it
    ends by C14 instead.

  Ids carry on from the highest id in the journal.

## Properties

- **C16** Exactly once. Across any mix of the failures above and any number of restarts, the producer's transcript holds
  each accepted message exactly once, as one user entry. The one exception is an Unsent message, which it does not hold
  at all. No message is ever delivered twice.
- **C17** Same pane, in order. Every answer prints in the chat pane and nowhere else, after its message, under its id.
  Answers print in the order of their messages, and each answer prints whole once. An answer cut off by a closing pane
  (C13) prints whole again at the next start.
- **C18** A failure prints a reason. Each failure in C5, C7, C8, C9, C10, C11, C12 and C14 prints a reason line in the
  chat pane, so no failure is silent. C13 is the one exception, because the pane is gone, and its recovery prints the
  answer instead.
- **C19** Nothing is lost on recovery. After any failure and the next start, every accepted message is in the journal
  with its text unchanged. It is either ended (Printed, or Unanswered or Unsent with a reason) or still open, and none
  has vanished.

# Knowledge

How work is done in this repository, written for the Consumer to retrieve. `nst bake knowledge/knowledge.md knowledge/baked.json`
turns it into the JSON a run reads.

## english
Keywords: english, log, status, error, message
Related: comments

Text that only machines read, such as logs, status lines and error messages, is written in English.

## comments
Keywords: comment, comments, summary
Related: english

Code comments are short English summaries that say why the code is there, not what it does.

## settings
Keywords: setting, settings, props, value
Related: machine

Every setting lives in Directory.Build.props; code reads it at run time and never writes the value a second time.

## machine
Keywords: machine, protected, home
Related: settings

What only one computer knows, such as its protected folders, goes in the machine file under the home folder, never in the repository.

## tests
Keywords: test, tests, behavior

One test per behavior that no other test guards, and each test file starts with a comment saying why it exists.

## inject
Keywords: static, class, constructor
Related: tests

A static class does not call other static classes of the repository; a class takes what it calls through its constructor.

## pin
Keywords: download, pin, sha-256, version
Related: settings

Anything downloaded is pinned to a version and its SHA-256, and refused when its bytes differ.

## exit
Keywords: exit, json, terminal

Success is judged by exit codes and JSON results, never by the text a terminal printed.

# Problems

- write the status line the build prints -> english
- what language should the warning a compiler shows be in -> english
- where does the path of this computer's backup drive go -> machine
- how many seconds to wait for the terminal layer, and where to put that number -> settings

# Held-out problems

The Producer never sees these; the Verifier measures a candidate on them as well.

- write the log line a failed download prints -> english
- pick the language for the crash report a tool writes -> english
- the folder that holds this laptop's private keys, where is it written down -> machine
- how long to wait for a download before giving up, and where that number lives -> settings

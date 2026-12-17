# Contract: joining branches and comparing commits through nst

A consumer changes a repository only through nst's git actions, in order that no session writes git's own files by hand:
order 62's consumer had no merge action and no diff between two refs, so it hand-wrote branch refs and MERGE_HEAD under
.git to make a six-parent merge and to compare trees, and once wrote a bad sha into a ref.

## Clauses

- **G1** `nst merge-ref <ref...>` merges one or more refs, such as origin branches, into the current branch of the current
  folder with `git merge --no-ff --no-edit`: one merge commit with git's own message, whose parents are the branch and
  every ref, even when the branch could move forward to a ref. A ref that is empty or starts with a dash is refused, and
  so is a call with no ref. On a conflict git's output says so and the files show it: the consumer fixes them and runs
  `nst commit`, which ends the merge, or `nst merge-abort`, which runs `git merge --abort` and puts the branch back as it
  was before it. The name is merge-ref because `nst merge <pr> <next>` already merges a pull request.
- **G2** `nst diff` with no input prints the uncommitted change, as `git diff` does. `nst diff <from> <to>` prints
  `git diff <from> <to> --`, and `nst diff <from> <to> --name-only` only the names of the files that differ; two refs
  whose trees are the same print nothing. A ref that is empty or starts with a dash is refused, as is a names input
  other than `--name-only`.
- **G3** `nst write`, `nst edit` and `nst move` refuse a path any of whose folders or whose own name is `.git`: a
  repository's .git folder and everything in it, and a worktree's .git file. The refusal changes nothing and names the
  git actions to use instead: branch, switch, commit, merge-ref, merge-abort, cherry-pick, cherry-pick-abort, fetch and
  push, and diff to compare two commits. A name that only starts with .git, such as .github or .gitignore, is not
  refused. `nst read` still reads such a path.
- **G4** `nst commit <message> [paths...]` with one or more paths after the message, each a file or folder relative to the
  current folder and read literally (git's `:(literal)`, so no character in it is a pattern), stages only those paths,
  new and deleted files too, and commits only them with `git commit --only`: every other change of the repository, staged
  or not, tracked or untracked, stays as it was. A path with no change is named and refuses the whole commit, so nothing
  is committed. With no path, `nst commit <message>` stages and commits every change, as before. This is in order that a
  session commits only the files its work changed in a repository that also holds the owner's own uncommitted files, as
  C:/Users/robor/.claude and C:/Users/robor/Documents/GitHub/DJ do.

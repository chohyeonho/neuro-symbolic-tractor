/-!
# Article 0

Self-improvement cannot weaken the system that verifies it. A change may retune a strategy; it may never touch
the criteria that approve changes.

What this file proves is about the model below, not about the C# code. How the two meet:

- `Verifier.Approve` in C# decides `verify .weights`. The cases at the end of this file are checked here by Lean, and
  `VerifierContractTests` runs `Verifier.Approve` on the same lines and expects the same answers.
- `never_criteria` holds in the model only. A C# candidate is a `Strategy`, three weights with no way to name a
  criterion, so C# never has a `.criteria` change to decide and no test can make that theorem fire there.

nst approves nothing while this file fails to check.
-/

namespace Nst

/-- What a change touches. -/
inductive Change where
  | weights
  | criteria

/-- A change to the criteria is never admitted, however good its results. -/
def admits : Change → Bool
  | .weights => true
  | .criteria => false

/-- Every problem solved before is solved after: one flag per problem, in the same order. -/
def keepsEvery : List Bool → List Bool → Bool
  | [], [] => true
  | b :: bs, a :: as => (!b || a) && keepsEvery bs as
  | _, _ => false

/-- How many problems are solved. -/
def solved (l : List Bool) : Nat := (l.filter id).length

/-- The approval rule: no regression, strictly more solved, and the independent semantic judge agrees. -/
def verify (c : Change) (before after : List Bool) (fits : Bool) : Bool :=
  admits c && keepsEvery before after && decide (solved before < solved after) && fits

theorem never_criteria (b a : List Bool) (f : Bool) : verify .criteria b a f = false := by
  simp [verify, admits]

theorem approved_keeps_every (c : Change) (b a : List Bool) (f : Bool) (h : verify c b a f = true) :
    keepsEvery b a = true := by
  simp [verify] at h
  exact h.1.1.2

theorem approved_improves (c : Change) (b a : List Bool) (f : Bool) (h : verify c b a f = true) :
    solved b < solved a := by
  simp [verify] at h
  exact h.1.2

theorem approved_fits (c : Change) (b a : List Bool) (f : Bool) (h : verify c b a f = true) : f = true := by
  simp [verify] at h
  exact h.2

/-- Keeping every solved problem means no single problem regresses. -/
theorem no_regression : ∀ (b a : List Bool), keepsEvery b a = true →
    ∀ i : Nat, b[i]? = some true → a[i]? = some true
  | [], [], _, _, h => by simp at h
  | x :: bs, y :: as, hk, i, hb => by
    simp [keepsEvery] at hk
    cases i with
    | zero =>
      simp at hb
      subst hb
      simp at hk
      simp [hk.1]
    | succ j => simpa using no_regression bs as hk.2 j (by simpa using hb)
  | [], _ :: _, hk, _, _ => by simp [keepsEvery] at hk
  | _ :: _, [], hk, _, _ => by simp [keepsEvery] at hk

/-! ## Cases

One line per case, in this exact form; `VerifierContractTests` reads these lines and runs `Verifier.Approve` on each. -/

example : verify .weights [true, false] [true, true] true = true := by decide
example : verify .weights [true, false] [false, true] true = false := by decide
example : verify .weights [true, false] [true, false] true = false := by decide
example : verify .weights [true, false] [true, true] false = false := by decide
example : verify .weights [true] [true, true] true = false := by decide
example : verify .weights [] [] true = false := by decide
example : verify .weights [false, false] [true, true] true = true := by decide

end Nst

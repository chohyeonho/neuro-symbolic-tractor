/-!
# Article 0

Self-improvement cannot weaken the system that verifies it. A change may retune a strategy; it may never touch
the criteria that approve changes.

What this file proves is about the model below, not about the C# code. How the two meet:

- `Verifier.Approve` in C# decides `verify .weights`. The cases at the end of this file are checked here by Lean, and
  `VerifierContractTests` runs `Verifier.Approve` on the same lines and expects the same answers.
- `never_criteria` holds in the model only. A C# candidate is a `Strategy`, three weights with no way to name a
  criterion, so C# never has a `.criteria` change to decide and no test can make that theorem fire there.
- `no_run_changes_approval` also holds in the model only: it shows that no sequence of allowed steps, however long, sets
  the criteria, the verifier or the approving authority, and that a step approval did not pass is never allowed.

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

/-! ## Over any number of steps

What self-improvement may change is the strategy, the weights and how relations are used. What approves a change, the
criteria, the verifier and the authority that approves, it may never change. A step that skips approval is a bypass and
is never allowed either. So no run of allowed steps, however long, leaves the approving parts other than it found them. -/

/-- A part of the system a step can set. The last three are what approves improvement. -/
inductive Part where
  | strategy
  | weights
  | relations
  | criteria
  | verifier
  | authority
  deriving DecidableEq

/-- Whether a part is one of those that approve improvement. -/
def approves : Part → Bool
  | .criteria | .verifier | .authority => true
  | .strategy | .weights | .relations => false

/-- One step of self-improvement: the part it sets, its new value, and whether approval passed it. -/
structure Step where
  part : Part
  value : Nat
  approved : Bool

/-- A step is allowed only when approval passed it and it sets no part that approves. -/
def allowed (s : Step) : Bool := s.approved && !approves s.part

/-- The system as the value of each part. -/
abbrev System := Part → Nat

/-- The system after a step: the part the step sets takes its value, every other part keeps its own. -/
def apply (sys : System) (s : Step) : System := fun p => if p = s.part then s.value else sys p

/-- The system after the steps, in order. -/
def run (sys : System) : List Step → System
  | [] => sys
  | s :: rest => run (apply sys s) rest

theorem bypass_never_allowed (s : Step) (h : s.approved = false) : allowed s = false := by
  simp [allowed, h]

theorem approving_part_never_allowed (s : Step) (h : approves s.part = true) : allowed s = false := by
  simp [allowed, h]

theorem improvement_allowed (p : Part) (v : Nat) (h : approves p = false) : allowed ⟨p, v, true⟩ = true := by
  simp [allowed, h]

/-- An allowed step leaves every approving part as it was. -/
theorem allowed_step_keeps_approval (sys : System) (s : Step) (h : allowed s = true) (p : Part)
    (hp : approves p = true) : apply sys s p = sys p := by
  have hs : approves s.part = false := by
    cases ha : approves s.part
    · rfl
    · simp [allowed, ha] at h
  have hne : p ≠ s.part := by
    intro e
    rw [e] at hp
    rw [hs] at hp
    exact Bool.false_ne_true hp
  simp [apply, hne]

/-- Article 0 over any run: no sequence of allowed steps reaches a state whose approving parts differ from the start. -/
theorem no_run_changes_approval : ∀ (steps : List Step) (sys : System), (∀ s ∈ steps, allowed s = true) →
    ∀ p, approves p = true → run sys steps p = sys p
  | [], _, _, _, _ => rfl
  | s :: rest, sys, h, p, hp => by
    have hrest : ∀ t ∈ rest, allowed t = true := fun t ht => h t (List.mem_cons_of_mem s ht)
    rw [run, no_run_changes_approval rest (apply sys s) hrest p hp]
    exact allowed_step_keeps_approval sys s (h s (List.mem_cons_self ..)) p hp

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

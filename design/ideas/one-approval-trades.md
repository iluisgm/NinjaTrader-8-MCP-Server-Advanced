# Idea: one approval per trade, a Reject button, and a pop-up for new plans

Status: **proposal, nothing built** (2026-09-30, owner's feedback after the trade-management test). Needs the owner's
answers below (DECISIONS D-056 candidate). The agent still never arms anything (D-001): every change keeps the owner's
click, it only moves where and how often the click happens.

## What the owner said (2026-09-30, Sim test p_0035–p_0039)

1. **Too many approvals.** "I approve the general idea, but scale in or scale out is part of the management of the
   trade. I should not be approving the management." Today each step is its own plan and its own Arm click (entry,
   scale-in, scale-out, exit), and each fires on the next bar close after its click, so a 4-minute trade is 4 clicks
   against the clock.
2. **No way to reject a draft.** The draft card offers Arm; its confirm row offers "Arm it" or "Cancel", and Cancel only
   closes the row. The draft stays. To get rid of it the owner has to ask the agent (discard) or wait for expiry.
3. **Plans arrive silently.** A pop-up (or Kaze's bubble) should say a new plan is here, what it does, and offer
   **Approve / Reject / Later**.

Also found in the same test: after a scale-in the position has two stops (one per plan), and a scale-out is refused
(`T15 STOP_NOT_OWNED`, p_0038) because it resizes only its parent's stop. Safe, but it blocks "scale out after scale in".

## Proposal

### A. One trade plan = entry + its management (one Arm)

An entry plan may carry a `manage` block: the same rules as a management plan (move_stop, breakeven, trail_stop,
scale_out, exit_all) plus a new **scale_in** rule, each with its own `after` condition (price, R, line, time, bars since
entry). Arming the entry arms the whole trade. When the entry fills, the management part starts by itself on the same
host chart; no second click. The card shows every rule in words before the one Arm click.

- Every order still passes the C# checks at the moment it is sent (T-checks for adds, §9.4 for exits), the ceiling, the
  daily loss limit, Sim/Playback only. Only the human click count changes.
- The trade keeps **one combined stop** for the whole position: a scale-in resizes that stop (and moves it only if the
  rule says so) instead of adding a second stop. That also fixes the scale-out-after-scale-in gap.
- Disarm on the card stops the management (the position and its stop stay; the owner is in charge again).
- Example: "long 1 at the close above the band; +2 after one bar if still above; sell 1 at 2R; exit all at 16:00" is
  one plan, one click.

### B. Reject on every draft card

A **Reject** button next to Arm. Reject ends the draft as `rejected` (new end state, archived, never armable again) and
the agent sees it in `list_plans` / `get_events` ("the trader rejected p_0040"). The confirm row keeps Arm it / Cancel
(Cancel = not now).

### C. A pop-up when a plan arrives

When the agent drafts (or replaces) a plan, a small NinjaTrader window pops up (or Kaze's speech bubble grows into
one): name, side, trigger, stop, size, risk, rules, expiry, and three buttons: **Approve** (= Arm, with the same checks
A1–A7), **Reject** (= B), **Later** (closes the pop-up; the draft stays in the Plans tab). It never approves by
itself, never steals focus while an order is being typed (inferred: needs a probe), and can be turned off in Controls.

## Order of work (suggested)

B first (small, window only, no order code), then C (window + Kaze), then A (plan language + engine + order code:
Sim only, many runs before it is trusted, like every order feature).

## Questions for the owner (defaults in brackets)

1. A: approve the "one plan per trade" direction, with scale_in as a management rule? [yes]
2. A: a scale-in resizes the one stop (same price) instead of adding a second stop? [yes: one stop per trade]
3. B: rejected drafts go to the Archive (kept 30 days like other ended plans)? [yes]
4. C: pop-up window, Kaze's bubble, or both? [a pop-up window; Kaze shows a short "new plan" bubble that opens it]
5. C: should Approve in the pop-up ask "are you sure?" like the card's confirm row? [yes, one confirm row inside the pop-up]

# Planted faults: what the offline tools find

Backlog, batch 3, item 6. Twenty small made-up `ZZ_` blocks, each with one fault a technician would know. **This list was written and committed before any block was made or any tool run.**
Everything is made up; no block comes from a real project.

*Expected* is what the tools' own descriptions promise: **named** = a check should list it by itself; **shown** = the facts are in an answer (a value, a condition), but no check calls it odd;
**knowledge** = the code alone cannot say it, one must know the machine.

| # | Language | Fault | Expected | Where |
|---|---|---|---|---|
| 1 | LAD | Two coils on one output, in two networks: the last one wins | named | `written_twice` |
| 2 | FBD | A valve block's input `Interlock` is wired to TRUE | named | `interlocks` |
| 3 | SCL | An on-delay whose time is T#0s | shown | `timers_and_limits` |
| 4 | LAD | An output is set and nowhere reset | shown | `why_off` |
| 5 | GRAPH | A step nobody can leave: no transition after it | named | `graph` |
| 6 | LAD | A sensor used the wrong way round: its comment says "1 = guard closed", the network asks for 0 | knowledge | `why_off` shows condition and comment |
| 7 | SCL | A limit in the wrong unit: the tag's comment says bar, the code compares with 6000.0 (mbar) | knowledge | `timers_and_limits` shows the value |
| 8 | GRAPH | A transition that is always true: the step is passed at once | named | `graph` |
| 9 | GRAPH | A transition that is always false: the sequence stops there | named | `graph` |
| 10 | GRAPH | A step no transition leads to | named | `graph` |
| 11 | LAD | A coil that can never be on: the same contact normally open and normally closed in series | shown | `why_off` |
| 12 | FBD | A valve block's input `Release` is left open | named | `interlocks` |
| 13 | SCL | A monitoring block that nothing calls | named | `never_used` |
| 14 | FBD | A jump passes over the network of an output, which keeps its last state | shown | `why_off` |
| 15 | SCL | Motor left and motor right without locking each other | knowledge | `why_off` shows both conditions |
| 16 | LAD | The manual branch goes round the guard: parallel to it instead of after it | shown | `why_off` |
| 17 | SCL | An output assigned twice in one block: the second line always wins | shown | `why_off` (`written_twice` counts a whole SCL block as one place) |
| 18 | LAD | An output waits for a memory bit that nothing writes | shown | `why_off` |
| 19 | SCL | Fill level: on below 80, off above 20, so the two limits are swapped | shown | `timers_and_limits` |
| 20 | FBD | One timer instance used for two on-delays | named | `written_twice` |

## Result (2026-12-28, build `5fc656f`)

An export folder with the 20 blocks, one GRAPH block without a fault, an OB, instance DBs and a tag table; asked: `what='all'`, five checks, and `why_off` for 13 outputs.

| | Faults | Which |
|---|---|---|
| **Named** by a check | 8 of 20 | 1, 2, 5, 8, 9, 10, 12, 13 |
| **Shown**, not called odd: the reader must notice | 8 of 20 | 3, 4, 11, 14, 16, 17, 18, 19 |
| **Knowledge** of the machine needed; the code's side is shown | 3 of 20 | 6, 7, 15 |
| **Missed**: expected by `written_twice`, not there | 1 of 20 | 20 |

- 19 of 20 went as expected; 20 did not. `what='all'` and *Worth a look* name 7 of the 8: an interlock input left **open** (12) is only in `what='interlocks'`, which was decided so earlier.
- "Shown" counts what is in the answers. Whether Claude, or a person, then sees the fault was **not** measured. For most of them `why_off` must be asked for that very output.
- No check named a fault in the block without one. Four rows of `written_twice` come from the way the GRAPH blocks were made (five copies write the same outputs), not from a fault.
- The blocks are far simpler than real ones, so these numbers say what kinds of fault are covered, not how many are found on a real PLC.

Found on the way and fixed: bug 130 (3: the timer called in SCL was "a library block") and bug 131 (19: a level at `%MD…` was "a memory bit"). New checks these faults suggest are items 14 and 17 in the backlog.

## Again with the six new checks (2026-12-29, backlog item 14)

The same export, with `what='odd_logic'` in `what='all'`:

| | 2026-12-28 | 2026-12-29 | New |
|---|---|---|---|
| **Named** by a check | 8 of 20 | 14 of 20 | 3, 4, 11, 17, 19, 20 |
| **Shown**, not called odd | 8 of 20 | 3 of 20 | 14, 16, 18 are left |
| **Knowledge** of the machine needed | 3 of 20 | 3 of 20 | |
| **Missed** | 1 of 20 | 0 | |

The checks were written with these faults in mind, so the new number says that they work, not that 14 of 20 faults on a real PLC are found. What they found on real PLCs is in the backlog, item 14.

## Open inputs and units (2026-12-29, backlog item 17)

The same export: `what='all'` now also names the release input left open (12), and `timers_and_limits` shows the limit in the wrong unit (7) as
`"ZZ_Pressure_07" > 6000.0 // Pressure in bar, 0 to 10`. The bridge does not call that one wrong: a person has to compare.

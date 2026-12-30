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

# Second round: 20 new faults

Backlog item 51. **This list was written and committed before any block was made or any tool run on it**, and is not changed afterwards; what turns out differently is said under the result.
Everything is made up. *Expected* has the same words as in the first round, from the tools' own descriptions; **missed** = no answer is expected to show it.

| # | Language | Fault | Expected | Where |
|---|---|---|---|---|
| 21 | LAD | The stop button opens when pressed (its comment says so), but the network asks for it closed the wrong way round: the motor runs only while stop is pressed | knowledge | `why_off` shows condition and comment |
| 22 | LAD | The self-holding contact goes round the stop button too: once started, the motor never stops | shown | `why_off` |
| 23 | SCL | A speed is a length divided by a time that is 0 after a restart; nothing asks for 0 first | shown | reading the block |
| 24 | SCL | Parts are counted without an edge: the counter goes up in every cycle while the sensor is on | shown | reading the block |
| 25 | LAD | An alarm is set and reset by the same condition in two networks: it never stays | shown | `why_off` |
| 26 | SCL | A timer is called only inside an IF: when the IF is false, it is not called and its output stays as it was | shown | reading the block |
| 27 | SCL | A measured position (Real) is compared with `= 100.0`: it is almost never exactly that | shown | `timers_and_limits` |
| 28 | SCL | A CASE sequence goes to step 30, and there is no branch 30: it stands still there | shown | reading the block |
| 29 | GRAPH | The step moves a cylinder out, the transition after it waits for the sensor "cylinder is in" | knowledge | `why_off` for the step shows sensor and comment |
| 30 | SCL | The scaling of an analogue value has its lower and upper limit swapped | shown | reading the block |

Five groups of six blocks each, built alike; in each group one copy is wrong:

| # | Language | Fault in one of six | Expected | Where |
|---|---|---|---|---|
| 31 | LAD | The door contact is missing | named | `built_alike` |
| 32 | LAD | The sensor of the neighbour station is used: the number was not changed after copying | named | `built_alike` |
| 33 | SCL | A time is T#20S, in the others T#2S | named | `built_alike` |
| 34 | LAD | One contact is negated | named | `built_alike` |
| 35 | FBD | The call uses the instance DB of another station | named | `built_alike`, `written_twice` |

Five of tags against hardware, on a scratch station with input, output and analogue modules:

| # | Fault | Expected | Where |
|---|---|---|---|
| 36 | Two digits swapped in a tag's address: no module is there | named | `tia_list_hardware what='addresses'` |
| 37 | Two tags with different names on the same input bit | named | the same |
| 38 | The program reads an input by its address, without a tag, where the module was before it got another address | named | the same |
| 39 | A Word tag begins at the last byte of a module: its second half is outside | named | the same |
| 40 | Two sensors are swapped: each tag's comment names the terminal of the other | knowledge | the hardware list shows address and slot, the comment is beside the tag |

## Result (2026-12-30)

21 to 35 as an export with one OB, one GRAPH sequence and one group of six copies without a fault; asked: seven checks, `what='all'`, and `why_off` for 14 operands. 36 to 40 in V20 on scratch stations, nothing saved.
*Before* is build `27a1cfc`, *after* is `d91c63a`.

| | Before | After | Which, after |
|---|---|---|---|
| **Named** by a check | 4 of 20 | 12 of 20 | before: 35, 36, 37, 38; new: 22, 25, 27, 28, 31, 32, 34, 39 |
| **Shown**, not called odd | 11 of 20 | 5 of 20 | 23, 24, 26, 30, 33 |
| **Knowledge** of the machine needed | 3 of 20 | 3 of 20 | 21, 29, 40 |
| **Not seen, or a wrong answer** | 2 of 20 | 0 | before: 22 and 39 |

- **The first number to go by is 4 of 20.** The list expected 9 named. `built_alike` found 1 of its 5: it left out blocks with fewer than three boxes and coils, and it does not compare SCL (33). A word half outside its module (39) was not seen.
- **22 was a wrong answer:** `why_off` said the motor is on "when TRUE". In LAD it took a self-holding contact for the coil. Found with it: a block that SCL calls through its instance DB "never runs" (29), and for 26 the IF round the timer was not named.
- *After* says that the new checks work, not that 12 of 20 faults on a real PLC are found: they were written with these faults in mind. The made-up blocks are also simpler than real ones.
- Not made into checks, because the same code is often written on purpose: a division without asking for 0 (23), counting without an edge (24), a timer called inside an IF (26), swapped limits of a scaling (30). They are in the answers.
- 33 stands alone in `timers_and_limits` (`T#20s` in one block, `T#2s` "in 5 blocks"), but nothing calls it odd: SCL is not compared.
- Nothing was said about the group and the sequence without a fault, but for three outputs both sequences write, which comes from the way they were made.

**The 20 of the first round again, with `d91c63a`:** 14 named, 3 shown, 3 knowledge, 0 missed; the same as on 2026-12-29.

**False alarms, before and after, on real exports:**

| | Project A | Project B | Line1 |
|---|---|---|---|
| `odd_logic`, lines | 20, then 20 | 16, then 18 | 16, then 16 |
| `built_alike`, differences | 43, then 43 | 34, then 34 | 15, then 15 |
| Words past their module | - | - | 0 of 15 words |

The two new lines are in one standard communication block: a bit is set and reset by the same signal, so the set does nothing. Both are true and harmless. *Equal*, *holds itself* and the CASE found nothing on the three, so for them only the
planted faults and the tests speak. The other checks gave the same results as before on Project A and Project B.

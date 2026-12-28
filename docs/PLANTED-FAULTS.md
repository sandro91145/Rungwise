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

# Checking against real cuts

The program checks its files by replaying them in software. That shows the G-code matches the design. It does not show what a real machine, real wood and real foam do with it. **No results have been recorded yet.** If you cut one of the jobs below, please fill in a copy of its table and send it in an issue.

Use a new project (**New**, then **Cut**), so that everyone cuts the same parts. Write down the program version, the machine and controller, the material and its measured thickness, and the speed and power. Measure with calipers, and measure each size three times.

## 1. Kerf test, laser or router

Cut page, **Kerf test**, **Save test file**. Ten 20 mm squares, cut on the line.

| Measure | Expected | Measured |
| --- | --- | --- |
| Ten squares pushed together | 200 mm less ten times the kerf | |
| Kerf entered in the program | | |

## 2. Spar fit test

**Spar fit test**, **Save fit test**, with the kerf from job 1 entered.

| Measure | Expected | Measured |
| --- | --- | --- |
| Real width of the spar | 5.00 mm | |
| Width of the slot marked 0 | 5.00 mm | |
| Width of the slot marked 30 | 5.30 mm | |
| Slot that fits best | | |

## 3. Root rib

**Parts to cut**, **My own numbers**, **All to 0**, then R1 to 1.

| Measure | Expected | Measured |
| --- | --- | --- |
| Length of the rib without its feet | read from the DXF | |
| Width of the top spar slot | 5.1 mm | |
| Depth of the top spar slot | 3.05 mm | |
| Is anything still attached? | no | |

## 4. Foam kerf test

**Foam, hot wire**, **Kerf**, **Save test file**, in scrap foam at least 50 mm thick.

| Measure | Expected | Measured |
| --- | --- | --- |
| Strips 1, 2 and 3 | | |
| Kerf and growth worked out by the program | | |

## 5. Foam core

Panel 2 of the new project, once with each end at the X/Y tower. Enter the kerf from job 4 first.

| Measure | Expected | Measured |
| --- | --- | --- |
| Chord, inner end | 200 mm | |
| Chord, outer end | 140 mm | |
| Greatest thickness, inner end | 24.0 mm | |
| Greatest thickness halfway along | read from the shape view | |
| Difference between the two halves | 0 | |
| Longest straight edge gap along the span | 0 | |

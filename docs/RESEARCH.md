# What builders want, and what this program does about it

Notes from reading manuals, product pages and forum threads in December 2026.

## The gap

Nobody joins the three steps. Analysis programs do not cut, cutting programs do not analyse, and Profili, which did both, was last updated in 2015 and runs only on Windows.

| Program | Aerodynamics | Built-up ribs | Hot wire |
| --- | --- | --- | --- |
| Profili 2.30c | XFOIL | yes | yes |
| WingHelper 1.8 | no | yes | no |
| devWing Foam | no | no | yes |
| DesignRC 1.9 | no | yes | no |
| XFLR5 | yes | no | no |
| HotWing, wingcut | no | no | yes |
| **Wing Profiler** | yes | yes | yes |

## What people complain about

| Complaint | Answer here |
| --- | --- |
| Dents of 0.07 to 0.5 mm in rib outlines beside the sheeting ([rc-network](https://www.rc-network.de/threads/winghelper.12068745/)) | Sheeting is taken off along the surface curve itself; a test checks the outline for dents |
| XFOIL and XFLR5 fail to converge at model Reynolds numbers | The neural model always answers, and says how sure it is |
| Which section suits *my* model? | The library is ranked at your Reynolds number and lift |
| Tapered foam panels come out wrong because the slow end melts more | Kerf follows the speed at each end, stretch by stretch, with a test cut to calibrate it |
| Tool compensation (G41) works on X and Y only, not on the second tower | Offsets are computed before the file is written, for both ends |
| Free tools without G93, so the ends drift out of step | G93 by default; two G94 modes for controllers without it |
| Mistakes show up only when the foam or wood is ruined | The finished file is replayed and refused if it is wrong |
| DXF files with open or doubled lines | One closed polyline per outline, in millimetres, on named layers |
| Spars that kink where the wing is cranked | A spar can stay one straight stick |
| Washout is hard to build flat | Tabs on each rib end on one plane |
| Nothing for Linux | Debian and Arch packages |

## Left out on purpose

- **Moulds and G-code for 3D milling.** The STL goes into any 3D CAM program, which does this better.
- **GMFC `.cut` files.** Profili writes them. Doing it without a sample file and a GMFC user to test with would be guessing.
- **XFOIL inverse design (MDES, QDES).** Dragging the outline and the optimiser cover the usual reasons for it.
- **Mach number effects.** Models fly far too slowly for them.
- **Fuselage and side-to-side stability.** XFLR5 is good at this. Balance, trim and roll with a tail are on the Simulate page since 0.2.

## Why C#

One language and one process, with no browser engine: the self-contained program is about 50 MB. Codex and Gemini were asked before starting and preferred Electron and C# with a web page respectively. Both would have worked, but each adds a bridge between two languages, and the drawings here need nothing a web page offers.

# Wing Profiler

Design a model-aircraft wing, see how it will fly, and cut it. One free program for Debian, Arch and Windows, in the spirit of Profili 2.

![Ribs nested on a sheet, with the cut path read back from the G-code](docs/cut.png)

## What it does

Rest the pointer on any control or result to see what it means.

**Airfoil.** 1,682 sections from the UIUC database, any NACA 4 or 5-digit code, and your own `.dat`, `.cor` or DXF files. Change thickness, camber, flap and trailing edge, or pull the outline by hand, and the polars follow as you type. Blend two sections, smooth a rough one, compare up to five, and lay a measured or XFOIL polar over the prediction.

**Best for my wing.** Ranks the whole library at your Reynolds number and lift in a few seconds. An optimiser can then reshape the winner.

**Tunnel.** Moving smoke, pressure, boundary layer, transition and separation at any angle and speed.

![Smoke and pressure around a section at 4 degrees](docs/tunnel.png)

**Wing.** Any number of sections with sweep, twist and dihedral, or a true ellipse. Gives stall speed, where the stall starts, glide, sink rate and balance point, with section data for the speed the model really flies at each lift. Click the stall chart to open that place on the wing in the Airfoil page or the tunnel.

**Structure.** Ribs with strip, tube, box, slotted or full-height spars, sheeting, leading and trailing edges, lightening holes, ailerons, half ribs, nose gauges, and building tabs that hold the washout on a flat board. A spar can stay one straight stick across a cranked wing. Shear webs are cut for every bay, with their grain upright. Single ribs can have their own wood, thickness, holes and number. The drawing shows every slot's size, and a click on it finds its settings.

**Simulate.** The whole model, with its tail:

- *Balance:* neutral point, stability margin, tail angle for level flight, roll rate.
- *Strength:* how much of the spar's strength a pull-up uses, where it breaks first, how far the tip bends.
- *Launch:* a hand launch or a glide from a height, flown in real time.
- *Power:* flight time, range, climb and top speed for a battery and motor.

![Balance and neutral point of a trainer](docs/simulate.png)

**Cut.** One button saves the G-code of every sheet, or of every foam core for both wing halves, and tells you if anything had to be left out. Cut the whole wing, one half, or just the two ribs you broke. Machines and materials are kept as presets. Pick your controller next to the save button: grbl (with FluidNC and grblHAL), LinuxCNC, Mach3 or Marlin.

| For | Files |
| --- | --- |
| Laser and router | G-code with kerf or tool offset, inside cuts first, holding tabs, depth passes, corner relief |
| Four-axis hot wire | G-code (XYUV, XYZA and others; G93 or G94) with a kerf that follows the local wire speed, spar slots, tube holes, sheeting allowance, both wing halves, and a printed setup sheet |
| Other CAM programs | DXF, SVG and HPGL with parts nested on your sheet size |
| Paper | Full-size PDF ribs, plan and foam guides on A4 or Letter pages with join marks |
| 3D printing | Watertight STL |

## Before anything is cut

The preview, the time estimate and the checks all use moves read back from the finished G-code, not the design it came from. A file is refused if the replay cuts into a part, leaves one attached, leaves the bed, moves fast through material, runs a stopped spindle through wood, or gives a foam core more than 0.1 mm off at the faces of the block. Between the faces a straight wire cannot follow every wing, so the program shows that error too and suggests where to divide the foam. Lines you add yourself are read too.

Those checks cannot see clamps, a wrong zero point or a badly set machine. Do a dry run first. **The files have been checked by replaying them in software. They have not yet been run on a real machine.** [docs/VALIDATION.md](docs/VALIDATION.md) has test jobs and a measuring sheet for anyone who can.

The kerf and spar fit tests on the Cut page measure your own laser, foam and spars, and are worth the ten minutes.

## Install

Download the file for your system from the [latest release](../../releases/latest).

| System | How |
| --- | --- |
| Debian 12 or newer | `sudo apt install ./wing-profiler_0.2.0_amd64.deb` |
| Arch | `sudo pacman -U wing-profiler-0.2.0-1-x86_64.pkg.tar.zst`, or from source: `cd packaging && makepkg -si` |
| Windows 10 and 11 | Run `wing-profiler-0.2.0-windows-x64.exe`. Nothing to install. It is not signed, so Windows may ask first. |
| Other Linux | Unpack `wing-profiler-0.2.0-linux-x64.tar.gz` and run `./install.sh` |

XFOIL is optional. If it is installed, **Run XFOIL** on the Airfoil page compares it with the built-in prediction.

## How far to trust the numbers

Section data comes from [NeuralFoil](https://github.com/peterdsharpe/NeuralFoil), a neural network trained on XFOIL. For a NACA 4412 at Re 1,000,000 it is within 0.03 in lift and 10 % in drag of XFOIL. Each result shows how sure the model is. The wing uses a lifting line, which suits slender wings with little sweep. Below about Re 40,000 the section data are weak, and the Wing page says so. Tunnel smoke is ideal flow at the predicted lift; the wake behind a stall is a sketch, not CFD.

Balance and roll come from a vortex lattice of the wing and a flat tail, checked against a textbook swept wing and a separate program. The body is not modelled. The strength page counts spars only, with handbook strengths, and does not check joints, webs or flutter. **It helps you choose a spar. It does not prove that a wing is safe:** load the real one before you fly it hard.

## Build

With the .NET 10 SDK:

```sh
dotnet run --project src/WingProfiler.App      # start it
dotnet test tests/WingProfiler.Tests           # all tests, no screen needed
packaging/build.sh linux windows               # release files in dist/
```

`src/WingProfiler.Core` holds the geometry, aerodynamics and file writers and has no user interface. `src/WingProfiler.App` is the program. [docs/RESEARCH.md](docs/RESEARCH.md) explains what builders asked for and what was left out.

## Credits

MIT licence. Includes NeuralFoil's network weights (MIT, Peter Sharpe), airfoil coordinates from the [UIUC Airfoil Data Site](https://m-selig.ae.illinois.edu/ads.html) (Michael Selig), and the EB Garamond, IBM Plex Mono and Inter fonts (OFL). Built on Avalonia, Clipper2 and netDxf. Not connected with Profili or its author.

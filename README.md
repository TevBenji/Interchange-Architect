# Interchange Architect

<img align="right" src="src/InterchangeArchitect/Properties/Thumbnail.png" alt="Interchange Architect" width="260">

<img alt="Version" src="https://img.shields.io/badge/version-1.0.0-1f6feb">
<a href="LICENSE"><img alt="Licence" src="https://img.shields.io/badge/licence-GPL--3.0-c2410c"></a>
<img alt="Game version" src="https://img.shields.io/badge/Cities%3A%20Skylines%20II-1.6-0e7490">

A Cities: Skylines II mod that designs and builds a highway interchange for the roads in front of you.

Building a clean interchange by hand takes hours of ramp work, and fixed interchange assets rarely match your road angles
or hills. Click the highways you want to join, check the preview, and press **Build**: the mod works out a design that
fits your angle, ground, traffic side and roads, and builds it with the game's own road tools.

<a href="#what-it-does">What it does</a> ·
<a href="#designs">Designs</a> ·
<a href="#how-to-use-it">How to use it</a> ·
<a href="#settings">Settings</a> ·
<a href="#known-limits">Known limits</a> ·
<a href="#works-with-other-mods">Works with other mods</a> ·
<a href="#how-it-works">How it works</a> ·
<a href="#building-from-source">Building from source</a>

<p>
<img src="src/InterchangeArchitect/Properties/Screenshots/01.png" alt="A turbine interchange built by the mod" width="49%">
<img src="src/InterchangeArchitect/Properties/Screenshots/04.png" alt="A cloverstack built by the mod" width="49%">
</p>

## What it does

- **Designs for your site**: any angle, flat or hilly ground, left- or right-hand traffic, and highways that don't line up.
- **No fixed templates**: designs are built from road engineering rules and scored against the proportions of about 400
  real interchanges.
- **Tight spots too**: where a full highway interchange has no room, it builds a city-road flyover instead of giving up,
  with a low bridge over a shallow cutting when space is very short.
- **One-way highways** that only leave or only arrive are joined as roads of their own.
- **Railways and paths** keep their line: tracks pass under highways in tunnels and cuttings, paths cross ramps on
  footbridges or through underpasses.
- **Streets too**: where only streets meet, a street flyover, an underpass in a cutting or a two-level roundabout, built of
  ordinary streets that keep their bus and bike lanes and pavements.
- **Keeps your Road Builder roads**: when your highways are Road Builder roads, the ramps match them.
- **Safe by default**: every piece is previewed at its planned height, nothing is built if the game refuses a piece, and
  every route and clearance is checked afterwards.
- **One-click removal** of the last build, with your road ends and the ground put back.
- **No other mods needed**: no Anarchy, Move It or Traffic mod.

## Designs

**Auto** picks the best design for the site and names it. You can also choose one yourself from the full list, with a
search box: trumpet, directional T, diamond, parclo, single-point, diverging diamond, dumbbell, cloverleaf, cloverstack,
turbine, windmill, clovermill, diverging windmill, stack, pretzel, street flyover, two-level roundabout and more. The ones
that fit come first; the others are greyed out with a short reason.

**Change this design** sets each turn to a loop, a flyover or a windmill ramp, adds or removes collector roads, and caps the
number of levels. **Save** keeps it under a name in the Custom part of the list. Saved designs keep their parts, not their
shape, so they fit any site of the same kind in any city.

## How to use it

1. Open the tool with **Ctrl+Shift+J** or its button in the toolbar.
2. Click each road to join, or click once on the ground near the gap to pick every open end there. Click a road again (or
   right-click near its end) to leave it out, **Ctrl+Z** to undo, **Esc** to clear. Click a highway that already meets
   another at grade and the interchange replaces that junction. **Draw an area instead** lets you click the corners round
   the ends yourself.
3. The panel says what it found, for example "8 open ends: two highways crossing at 72°", and marks each end on the map:
   green where traffic comes in, orange where it goes out, blue for both.
4. The design appears on the map, coloured by level, with a ring where two roads cross and the ground it will reshape.
   **Next design** shows the next best. When the road ends are close together, the last stretch of each road inside the
   area is rebuilt as part of the interchange and shows in red. A stretch with buildings, zoning, transit stops or another
   road joined to it is never touched. When a turn still doesn't fit, **Make it bigger** grows the area and designs again.
5. **Build**. The ground is shaped first, then every road goes in at once. If the game refuses any piece, nothing is built
   and the panel says what and where. Afterwards it reports what it checked: every piece built, every crossing high enough,
   no ramp joined to a road it should cross, every way through drivable.
6. **Remove last interchange** takes away the last build, puts your road ends and any rebuilt stretch back, and restores the
   ground. It works until you build another interchange or load a city.

## Settings

Every setting is in the panel and designs again when changed.

| Setting | Default | What it does |
|---|---|---|
| Priority | Balanced | What to favour when several designs fit: Balanced, Traffic flow, Looks, Compact, Cheapest, Low profile, Quiet, Fits the land, Room to grow or Safety |
| Size | Middle | From Compact (city-friendly lengths) to Realistic (full real-world ramp and merge lengths) |
| Shape the ground | On | Cuts and fills so ramps sit on embankments instead of tall bridges; undone on removal |
| Lanes | Auto | Set one road end's lanes by hand; the design splits the road where you ask |
| Design type | Auto | Pick a named design yourself, or one you saved |

Traffic side follows your city's setting. The hotkey can be changed in Options → Interchange Architect.

## Known limits

- It joins open road ends or replaces one at-grade highway junction. It doesn't rebuild an existing interchange in place.
- Designs are scored on geometry, lane balance and engineering rules, not on your city's measured traffic.
- A road stretch with buildings, zoning, transit stops or another road joined to it is never rebuilt: clear a little
  space or draw a wider area when a site is tight.
- It builds with the game's own highways, or matching Road Builder roads, and adds no road assets of its own.
- Built for Cities: Skylines II 1.6.

## Works with other mods

- **[Road Builder](https://mods.paradoxplaza.com/mods/87190/Windows)**: when your highways are Road Builder roads and Road
  Builder is installed, the ramps are made in the same style.
- **Traffic**: the mod doesn't change its rules. The panel warns you when building would reset lane connections you set on
  the joined road ends or on a stretch it rebuilds.
- Nothing else is needed: no Anarchy, Move It or Traffic mod.

## How it works

- **Reading the site.** The game side reads each open road end: where it is, which way it points, how high it sits and how
  many lanes come in and go out. The ground under the area is copied in as a height grid.
- **Designing.** The planner, plain C# with no game types, builds candidate designs from turn types (loops, flyovers,
  windmill ramps, collector roads), lays out each ramp with real curve and merge lengths, and gives every crossing its own
  level. Each candidate is checked against road rules and against what the game itself refuses to build, then scored
  against real-world proportions. The best one is shown; the rest wait behind **Next design**.
- **Building.** The ground is shaped first, then every piece is sent through the game's own road tools in one step. The
  build is checked afterwards, and removal puts back exactly what it replaced.
- The planner runs outside the game, so it's tested on thousands of generated sites as well as players' own.

## Found a bug?

Click **Report a bug** in Options → Interchange Architect, or [open an issue](https://github.com/TevBenji/Interchange-Architect/issues).
Add a screenshot and the log at
`%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Logs\InterchangeArchitect.log`.

## Building from source

<img alt=".NET Framework 4.8" src="https://img.shields.io/badge/.NET%20Framework-4.8-512bd4?logo=dotnet&logoColor=white">
<img alt="C# 9" src="https://img.shields.io/badge/C%23-9-239120">
<img alt="Unity ECS" src="https://img.shields.io/badge/Unity-ECS-222222?logo=unity&logoColor=white">
<img alt="React" src="https://img.shields.io/badge/React-18-087ea4?logo=react&logoColor=white">
<img alt="TypeScript" src="https://img.shields.io/badge/TypeScript-5-3178c6?logo=typescript&logoColor=white">

**Requirements:** Windows, Cities: Skylines II, the .NET SDK 9 or later, and Node.js 18 or later. The mod targets
.NET Framework 4.8 with C# 9 and compiles against the game's own assemblies.

```powershell
git clone https://github.com/TevBenji/Interchange-Architect.git
cd Interchange-Architect/src/InterchangeArchitect.UI
npm ci
cd ../..
dotnet build InterchangeArchitect.sln -c Release
```

The build writes the mod, including the panel bundle, to `src/InterchangeArchitect/bin/Release`. If the game is not
installed under `D:\Steam`, point the build at it:
`-p:ManagedPath="<Steam library>\steamapps\common\Cities Skylines II\Cities2_Data\Managed"`. Building never installs the
mod. To install a build by hand, close the game and copy everything in `src/InterchangeArchitect/bin/Release` into
`%USERPROFILE%\AppData\LocalLow\Colossal Order\Cities Skylines II\Mods\InterchangeArchitect`.

| Folder | What's in it |
|---|---|
| `src/InterchangeArchitect.Core` | The planner: pure C#, no game types, so it runs and is tested outside the game |
| `src/InterchangeArchitect` | The mod: the tool, the preview, the build and its checks, removal and the settings |
| `src/InterchangeArchitect.UI` | The panel: React and TypeScript, bundled for the game's UI |
| `tools` | The Paradox Mods publishing script |

## More mods by me

- **[Big City Performance](https://mods.paradoxplaza.com/mods/166756/Windows)**: a million-person city runs at about normal speed instead of crawling.
- **[Footbridge Builder](https://mods.paradoxplaza.com/mods/166416/Windows)**: point at a road and it builds a pedestrian bridge that cims use.
- **[Stepped Streets](https://mods.paradoxplaza.com/mods/166090/Windows)**: draw an area on a hillside and it builds a whole neighbourhood.

## Credits

Interchange Architect is made by [TevBenji](https://github.com/TevBenji). The tool, panel, build steps and test plumbing
started from the same author's **[Stepped Streets](https://github.com/TevBenji/Stepped-Streets)**,
**[Footbridge Builder](https://github.com/TevBenji/Footbridge-Builder)** and
**[Big City Performance](https://github.com/TevBenji/Big-City-Performance)**. It uses patterns from ParkManager by
tomkpunkt, Grid Road Generator by Ti4goc and CS2-NetworkTools by Luca Rager. Real-world proportions were measured from
OpenStreetMap data (© OpenStreetMap contributors, ODbL). The full, file-by-file account is in [CREDITS.md](CREDITS.md).

## Licence

Released under the [GNU General Public License v3.0](LICENSE). Cities: Skylines II is a trademark of Paradox Interactive;
this is an independent mod, not made or endorsed by Paradox Interactive or Colossal Order.

# NukeOps.NX plugin (the shipped NX mod)

One DLL, `NukeOps_NX_<version>.dll`, installed in `BepInEx/plugins/com.nikkorap.blueprinter/addons/NukeOps_NX/` with a `meta.json`.
It carries:
- the aircraft bundle, embedded as `NukeOps_NX.nobp`. Blueprinter 2.x loads `.nobp` manifest resources from loaded plugin assemblies (the same pattern as Aryx's aircraft DLLs and Kar);
- NX code, starting with the flight-control system (roadmap: `MASTER/NX_FLIGHT_MODEL_ROADMAP.md`).

`tools/Build-NX.ps1 -Version X` builds the bundle, then this project with `-p:NxVersion=X -p:NobpPath=07_BUILDS/Nuke Ops NX_X.nobp`, and `-Install` replaces any loose `.nobp` with the DLL.
Never install the loose `.nobp` and the DLL together: they would register the same aircraft twice.
Compile references point at the local game install; nothing from the game ships.

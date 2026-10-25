# 1.0.17 source publication checks

This fork publishes the local 1.0.17 implementation. The screenshots in
`docs/images` are user-supplied examples of the header, agent popup and tray menu;
they are not a claim that every Desktop version or window layout has been tested.

## Reproducible checks

Run `pwsh -File build.ps1` from the repository root. It builds the application,
runs its self-tests, position model, hotkey availability probe and deterministic
fixture expectations, then publishes a self-contained Windows x64 executable.
Hotkey registration may be unavailable when another process owns the shortcut.

The self-tests cover metrics, response attribution, independent agent identity,
header layout/recovery, session binding and startup policy. Synthetic rendering
is available with `CodexStatusbar.exe --render-probe <output-directory>`.

## Known limits

- Input-box docking has many bugs. Use it at your discretion; header display is
  recommended.
- Window switches can temporarily select a compact layout. The recovery fixes
  do not establish that transient compaction is eliminated in every case.
- A real Windows reboot and automatic startup acceptance remains pending.
  Do not infer reboot success from build or self-test results.
- Codex Desktop internal logs, IPC and accessibility structure can change.
- Approximate response throughput is not decoder speed. Missing measurements
  remain unknown instead of being fabricated.

Local captures, process identifiers, machine paths and investigation backups are
not included in this publication's new files. No installer or reboot is required
to run the source checks.

## Source-publication validation (2026-10-25)

- Release build: zero warnings and zero errors; application self-tests and
  position-model checks passed.
- Python fixture expectations: passed using the Python 3 launcher (`py -3`).
- Production render probe: 158 cases, zero clipped-text cases.
- No installation, startup registration changes or reboot was performed for
  this source publication.

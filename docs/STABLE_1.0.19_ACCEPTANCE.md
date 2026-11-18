# CodexStatusbar 1.0.19 acceptance

## Build

- The Windows x64 build succeeded with zero warnings and errors. All 1,068 application self-checks and 48 fixture expectations passed.
- All 158 statusbar rendering cases completed without clipped text. Header regressions cover side-panel widths and transcript bounds that encroach on the header.
- Compatibility tests cover migration from saved composer docking to the top header, with theme, scale, and startup preference preserved.
- Windows PowerShell 5.1 passed seven installer readiness checks and four startup preference checks. The published Setup was built with Inno Setup 7.1.1.

## Installer

Tested on Windows 11 x64 under a regular current-user installation:

- Setup upgraded the prior 1.0.18 installation to 1.0.19. It preserved settings other than the expected schema migration, kept the enabled startup option, and registered the Windows uninstall entry.
- The backup was written to the physical target of an existing directory junction with Inno Setup RedirectionGuard enabled.
- The registered uninstaller removed the program, its startup task, and its uninstall entry. The settings file kept its original SHA-256.
- A reinstall from the same Setup restored the application and startup registration and kept the settings file at the same SHA-256. The statusbar attached to the same live Codex process and displayed in the chat header.
- An isolated installer fixture also exercised first install, upgrade, uninstall, and an injected installation failure.

The logon task registration was verified. A Windows reboot and subsequent automatic logon launch were not part of this acceptance.

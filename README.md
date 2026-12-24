# DPM

An offline password manager.

- **Windows** app in `src/` (C#, WPF, .NET 10). Unlocks with a key file on a removable drive,
  protected by Windows Hello and optionally a passphrase.
- **Linux / macOS** app in `xplat/` (C#, Avalonia 11, .NET 10). Unlocks with the key file's
  passphrase. It shares the encryption, import, sync and leak-check code with the Windows app
  by linking files from `src/`.

The vault is one AES-256-GCM encrypted file. The app does not use the network, with two
exceptions that only run when you press their button: LAN sync between your own computers,
and an online leak check that never sends a password (k-anonymity range query).

## Build

Windows app (on Windows, .NET 10 SDK):

    ./build.ps1

Linux / macOS packages (cross-built on Windows, PowerShell):

    ./xplat/build.ps1

Tests for the shared and cross-platform code:

    dotnet run --project xplat/tests -c Release

`README.txt` is the user manual for the Windows app; `xplat/README.txt` covers Linux and macOS.

## Status

Personal project. The Linux build has had little real-world testing. No warranty: keep your
recovery key, and keep backups.

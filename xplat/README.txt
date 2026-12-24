DPM for Linux and macOS
=======================

This is the same offline password vault as the Windows program, for Ubuntu (and other Linux
desktops) and for Macs. It opens the same vault file and the same key file.

One difference: Windows Hello does not exist on Linux or macOS. Here the key file is opened
with a PASSPHRASE that you type. (A key file can hold both: Windows Hello for the Windows PC and
a passphrase for everything else.)

PLEASE READ THIS FIRST
----------------------
These programs were built on a Windows PC. They were tested there (the program runs on Windows
too), but they have NOT yet been started on a real Linux or Mac computer, because none was
available. Everything below about Linux and macOS is written from the documentation of the tools
involved, not from a test run. The first start on your machine is the first real test. Keep the
Windows copy of your vault until you have seen this version open it.


1. UBUNTU / LINUX
-----------------
You need the file   dpm-linux-x64.tar.gz    (normal PCs and laptops)
or                  dpm-linux-arm64.tar.gz  (ARM machines, e.g. a Raspberry Pi)
from the "dist" folder. Copy it to the Linux computer, for example on a USB stick.

  a) Unpack it: in the Files app, right-click the archive and choose "Extract Here".
     You get a folder named dpm-linux-x64.
  b) Right-click an empty spot inside that folder and choose "Open in Terminal".
  c) Type this and press Enter:

         sh install.sh

That is all. The script does not ask for a password and does not use the internet. It
  - copies the program to            ~/.local/share/dpm-app/
  - adds "DPM" to the app overview   ~/.local/share/applications/dpm.desktop
  - prints what it did.
Then press the Super (Windows) key, type DPM and press Enter. If DPM is not listed straight
away, log out and in once.

Running install.sh again later (with a newer archive) updates the program. It never touches
your vault.

To remove the program again (your vault stays):
    rm -rf ~/.local/share/dpm-app ~/.local/share/applications/dpm.desktop

What the program needs from the system
  A normal Ubuntu Desktop 24.04 has all of this already. For other systems, these are the
  system libraries the program's parts load (read from the files themselves):
    libX11, libICE, libSM, libXext, libXi, libXrandr, libXcursor, libXfixes  (the X11 window system)
    libfontconfig                                                           (finding fonts)
    libGL                                                                   (drawing; falls back to software if missing)
    libgtk-3, libglib-2.0                                                   (only for the file chooser, see below)
    libssl / libcrypto (OpenSSL)                                            (the encryption itself)
  and at least one monospaced font (DejaVu Sans Mono, Liberation Mono, Ubuntu Mono or Noto Sans Mono).
  If something is missing on a minimal system, this installs it on Ubuntu/Debian:
    sudo apt install libx11-6 libice6 libsm6 libfontconfig1 libgtk-3-0 libssl3 fonts-dejavu-core

  Wayland: Ubuntu uses Wayland by default. DPM is an X11 program and runs there through
  XWayland, which Ubuntu installs and starts by itself. Nothing to set up.

Things that may behave differently on Linux (not yet seen on a real machine)
  - File chooser (BROWSE, IMPORT, EXPORT, restore backup): uses the desktop's own file dialog.
    If the system offers none, DPM asks you to type the full path instead.
  - Clipboard: a copied password is removed after 20 seconds if it is still there. A clipboard
    HISTORY tool (GNOME extensions, KDE Klipper, CopyQ...) may already have kept its own copy.
    DPM marks the password with the hint KDE's Klipper respects; other tools may ignore it.
    If you use a clipboard history tool, exclude DPM in it or clear its history yourself.
  - The key drive: DPM locks when the key file disappears. Unmount ("eject") the USB stick
    properly; a stick that is just pulled is noticed within a couple of seconds as well.
  - Locking the screen or closing the laptop lid: DPM notices that the computer was asleep and
    locks when it wakes up. It does not notice a plain screen lock; it then locks after its usual
    10 minutes without input. Press LOCK (Ctrl+L) before you walk away.


2. MAC
------
You need the file   dpm-macos-arm64.tar.gz  (Macs with an Apple chip: M1, M2, M3, M4...)
or                  dpm-macos-x64.tar.gz    (older Macs with an Intel chip)
from the "dist" folder. Apple menu > About This Mac tells you which chip you have.
macOS 14 (Sonoma) or newer is required.

  a) Copy the archive to the Mac and double-click it. You get a folder named dpm-macos-arm64
     with three things in it: DPM (the app), "Install DPM.command" and this README.
  b) Double-click "Install DPM.command". A Terminal window opens, does its work and says what
     it did. You can then close it.
  c) Open Finder > Go > Home, open the Applications folder there, and double-click DPM.

What the install step does, and why it is needed
  - It copies DPM.app into the Applications folder inside your home folder (no password needed).
  - It removes the "this file was downloaded" mark from that copy.
  - It gives the app a local signature ("ad-hoc signing", with Apple's own codesign tool, which is
    part of macOS). Macs with an Apple chip refuse to run ANY program that has no signature at
    all, and a program built on Windows has none that macOS has checked. Without this step
    the app would simply be "killed" at start.
  It does not use the internet and does not ask for your password.

What macOS will probably ask you (Gatekeeper)
  DPM is not signed with a paid Apple developer certificate and is not "notarised" by Apple.
  macOS is suspicious of such programs when they arrive from the internet (browser download,
  AirDrop, e-mail, chat). Files copied from a USB stick usually do not carry that mark.
  If macOS refuses to open "Install DPM.command" or DPM itself with a message like
  "Apple could not verify ... is free of malware" or "cannot be opened because it is from an
  unidentified developer":
    1. Press Done / Cancel in that message (not "Move to Bin").
    2. Open the Apple menu > System Settings > Privacy & Security and scroll down.
    3. There is a line about the blocked file with a button "Open Anyway". Press it, confirm
       with your Mac password or Touch ID, and choose Open.
  This is needed once per file. On macOS 14 you can instead right-click the file and choose
  Open; from macOS 15 on Apple removed that shortcut and only the Settings way works.
  A way round the question for the install script: open the Terminal app, type   bash   and a
  space, drag "Install DPM.command" into the Terminal window, press Enter.

  If the script says the "codesign" tool is missing: it normally comes with macOS. Running
      xcode-select --install
  in Terminal installs Apple's Command Line Tools, which contain it (that is an Apple download).

To remove the program again (your vault stays): drag DPM from your Applications folder to the Bin.

Things that may behave differently on a Mac (not yet seen on a real machine)
  - Keyboard: use Cmd where Windows uses Ctrl (Cmd+L lock, Cmd+N new, Cmd+F search, Cmd+Z undo delete).
  - The menu bar shows a small standard menu with "About Avalonia" (the toolkit DPM is drawn with).
  - Clipboard: a copied password is removed after 20 seconds if it is still there, and it is marked
    as "concealed", which clipboard managers that follow the nspasteboard.org rule leave out of
    their history. Universal Clipboard (copy on the Mac, paste on the iPhone) may still carry it
    during those 20 seconds.
  - The first time DPM reads a USB stick or your Desktop/Documents folder, macOS may ask whether
    DPM may access it. Say yes, or DPM cannot see the key file there.
  - The app icon was generated from the small Windows icon and may look rough.


3. WHERE YOUR DATA IS KEPT
--------------------------
The vault (vault.dpm), settings.json and the daily backups (folder "backups") are in ONE folder.
The lock screen shows its exact place in the line "vault :".

  Installed with install.sh (Linux)          ~/.local/share/dpm
                                             (or $XDG_DATA_HOME/dpm if your system sets that)
  DPM.app (Mac)                              ~/Library/Application Support/DPM
  Program file started straight from a       a folder named "data" beside the program file
  folder you can write to, e.g. a USB stick  (portable, like the Windows version)
  (not installed, not an .app)

  "~" means your home folder. Folders starting with a dot are hidden: in the Ubuntu Files app
  press Ctrl+H to see them. On a Mac, in Finder choose Go > Go to Folder and paste the path.

  The rule in full: a "data" folder beside the program is used if there is one. Otherwise a
  program folder that can be written to is used (portable) unless the environment variable
  DPM_PORTABLE is set to 0. Otherwise the per-user folder above is used. Two cases are never
  portable and always use the per-user folder: a copy installed by install.sh, and DPM.app.

  On Linux and macOS these files and folders are readable by your user account only.
  The vault and the backups are encrypted. settings.json is not (it holds no passwords, only
  things like the colour theme and the path of the key file).


4. FIRST START
--------------
New vault:
  Type or BROWSE to the place for the key file (best: a USB stick, e.g. /media/you/STICK/dpm-key.txt
  on Ubuntu or /Volumes/STICK/dpm-key.txt on a Mac), press CREATE NEW VAULT and choose a
  passphrase of at least 12 characters. DPM then shows the RECOVERY KEY once: write it on paper.
  From then on you need the key file AND the passphrase to unlock. The recovery key alone also
  opens the vault, so keep that paper safe.

Bringing your vault from the Windows PC:
  1. On the Windows PC, unlock DPM and choose MENU > Set key file passphrase. Pick a passphrase
     of at least 12 characters. The key file on your USB stick now opens with Windows Hello
     (on that PC) or with the passphrase (anywhere). Without this step DPM on Linux/Mac says:
     "This key file has no passphrase yet."
  2. Copy the file vault.dpm from the Windows program's "data" folder into the data folder on
     the Linux or Mac computer (section 3). Start DPM there once first so the folder exists and
     the lock screen tells you where it is; then close DPM, copy the file in, start DPM again.
  3. Plug in the USB stick, press BROWSE, pick the key file, type the passphrase, UNLOCK.
  The recovery key written down on Windows works here as well (USE RECOVERY KEY).

Taking a vault from Linux/Mac to Windows:
  Copy vault.dpm into the "data" folder beside DPM.exe. A key file made on Linux/Mac has only a
  passphrase and no Windows Hello part. Use the passphrase unlock of the Windows version if it
  offers one; if it does not, unlock on Windows with USE RECOVERY KEY and then make a new key
  file there (MENU > Make a new key file).

Keeping two computers the same afterwards:
  MENU > LAN sync with another computer, on both, while both are on the same home network. Both
  must have the same vault unlocked. It works between Windows, Linux and Mac. On Ubuntu the
  firewall is off by default; if you switched it on, allow port 47600 for the moment
  (sudo ufw allow 47600/tcp). On a Mac, allow the incoming connection when macOS asks.

  Do not use one shared data folder (for example on a USB stick) from Windows and Linux/Mac in
  turns: settings.json remembers the place of the key file, and such a path is written
  differently on each system, so each system would keep forgetting it. Copying vault.dpm or
  using LAN sync is fine.


5. WHAT THIS VERSION DOES AND DOES NOT DO
-----------------------------------------
It has: lock screen with key file + passphrase, recovery key, auto-lock (10 minutes idle, key
file removed, computer woke from sleep, program closed), the grouped and searchable account list,
copy user / copy password (clipboard cleared after 20 seconds), show/hide, open the website,
add/edit with the password generator and old-password history, trash with undo, import with
preview, export (text, CSV, JSON), health check with the optional online leak check, LAN sync,
daily encrypted backups and restore, tidy site names, undo an import, the seven colour themes,
show recovery key, change the key file passphrase, make a new key file.

It does not have (these exist only in the Windows version):
  - Windows Hello
  - background pictures, videos and the slideshow
  - hiding the window from screenshots and screen sharing
  - printing the emergency sheet (write the recovery key down by hand instead)

The internet is used by nothing in DPM except, when you press the button and confirm, the
"CHECK FOR LEAKS (ONLINE)" button in the health check. LAN sync talks only to the address you
type, and only inside your own network.


6. USING THE PROGRAM FILE WITHOUT INSTALLING (portable)
-------------------------------------------------------
The folders publish/linux-x64, publish/linux-arm64, publish/osx-arm64 and publish/osx-x64 each
hold one file named dpm. That file is the whole program. Copied to a folder or USB stick, it
keeps its vault in a "data" folder beside itself. A file copied from Windows is not marked as
a program, so once, in a Terminal opened in its folder:

  Linux:   chmod +x dpm
           ./dpm

  Mac:     chmod +x dpm
           xattr -d com.apple.quarantine dpm      (only needed if the file was downloaded; an
                                                   error "No such xattr" is fine)
           codesign --force --sign - dpm          (needed on Macs with an Apple chip)
           ./dpm
  On a Mac the app from section 2 is the better way: a bare program file started this way keeps
  a Terminal window open while it runs.

  At its first start the program unpacks a few of its own parts into a hidden folder named .net
  in your home folder (~/.net/dpm/...). That is normal for this kind of single-file program.
  Deleting that folder is harmless; it is made again.


7. BUILDING IT YOURSELF (for whoever maintains this)
----------------------------------------------------
On Windows with the .NET 10 SDK:   powershell -File build.ps1
It runs the tests (folder "tests"), publishes the four program files into "publish" and packs
the four archives into "dist". The user interface is Avalonia UI 11 (fetched from nuget.org on
the first build; that is the only download). The encryption, importer, health check and sync
code is the Windows version's own code from ..\src, used directly and not copied.

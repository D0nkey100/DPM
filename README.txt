DPM - offline password manager
==============================

Run:      app\DPM.exe
Source:   src\   (rebuild with build.ps1)

HOW IT IS LOCKED
- First run: plug in the USB drive, click CREATE VAULT. Windows Hello asks you to sign in 3 times.
- A random 256-bit key is written to F:\dpm-key.txt. That text file is itself encrypted with a
  Windows Hello key that only exists on this PC, so the file is useless anywhere else.
- Passwords live in app\data\vault.dpm, encrypted with AES-256-GCM. Nothing is ever stored in
  plain text. To open the vault you need the drive AND your Hello sign-in on this PC.
- Pull the drive out and the vault locks itself. It also locks after 10 idle minutes.
- The app has no network code at all.

DO NOT LOSE ACCESS
- If the USB drive dies, or Windows / Windows Hello is reset, the key file stops working.
- The RECOVERY KEY shown at setup (also under KEY > Show recovery key) is the only other way in.
  Write it on paper. If you choose not to keep it, there is no way back in.
- Back up app\data\vault.dpm now and then (it is encrypted, safe to copy anywhere).
- You can copy F:\dpm-key.txt to a second USB drive as a spare (it still needs this PC's Hello).

USING IT
- + NEW (Ctrl+N)  add an account, with a generated password ready to go
- GEN             make a new password and copy it
- search box      (Ctrl+F) filters by site, URL, username, notes
- USER / PASS     copy; a copied password is wiped from the clipboard after 20 seconds
- IMPORT          Excel (.xlsx), CSV, or browser / password-manager exports. Messy sheets are fine:
                  tables with a header row anywhere, plus blocks like
                      Nitrado
                      Email     | me@mail.com
                      Username  | bob
                      Password  | 12345
                  You get a preview first; lines it could not understand are listed there.
                  Duplicates are left out. CONFLICT = same site + username as the vault but a
                  different password: choose ADD AS NEW, UPDATE OLD or SKIP per line.
                  LAYOUT REPORT saves the sheet's shape with every value masked (no passwords).
                  From a Mac (Apple Passwords): open the Passwords app, File > Export All
                  Passwords to File (older macOS: System Settings > Passwords > the "..." button,
                  or Safari > File > Export > Passwords). Bring Passwords.csv over on the USB
                  drive and IMPORT it. Accounts already in the vault are left out, changed
                  passwords show as CONFLICT, and two-factor setup keys are kept in the notes.
                  Say yes when DPM offers to delete the file, and delete the copy on the Mac.
- GO              open the site in your browser and copy the password, to try it
- [ ?] / [OK]     click after a password really logged you in, to mark it as working
- old passwords   changing a password keeps the previous ones; see them under EDIT
- EXPORT          fancy text document, browser CSV (Chrome / Edge / Firefox), or JSON.
                  All plain text - only works while unlocked
- groups          accounts are grouped by website (mail.google.com + accounts.google.com ->
                  google.com). Click a group header to fold it; FOLD folds or unfolds all
- CHECK           password health: weak, reused, duplicate, two-passwords-for-one-login, old.
                  Offline estimate; one button moves exact duplicates to the trash
- DEL             moves an account to the trash (Ctrl+Z undoes it). MENU > Trash to restore
                  or delete forever; the trash empties itself after 30 days
- backups         one encrypted copy of the vault per day, 30 days kept, in app\data\backups.
                  MENU > Restore a backup / Also back up to another folder (use another drive!)
- auto-lock       also locks when Windows is locked, you sign out, or the PC sleeps
- MENU            trash, backups, background image ("bg dim" slider at the bottom), key tools
                  Theme: seven colour themes.
                  Random background from folder (Ctrl+B): a random picture from the
                  background folders you chose under MENU > Background folders. The picture
                  is copied to app\data so it still shows when the drive is unplugged.
                  Tidy site names: rename sites written in more than one way.
                  Undo an import: move everything one import added to the trash.
                  Backgrounds: Browse backgrounds (thumbnail browser), Background folders
                  (several allowed), Slideshow (30 s to 1 h), Move background (Ctrl+M: drag or
                  arrow keys, C centres, A automatic, Esc ends), Show the whole picture,
                  Auto-frame faces. Pictures, GIFs and videos (mp4, mov, webm, mkv) work; GIFs
                  and videos need FFmpeg, and DPM asks before using the ffmpeg.exe it finds.
                  The "panels" slider next to "bg dim" makes the panels more see-through.
                  Hide DPM from screenshots and screen sharing: on by default; untick it to
                  take a screenshot, then tick it again.
                  Print emergency sheet: one page with the recovery key and restore steps.
                  CHECK > CHECK FOR LEAKS (ONLINE): the only thing that uses the internet, and
                  only when pressed. Sends 5 characters of each password's fingerprint, never
                  the password.
                  Set key file passphrase (for Linux / Mac): adds a passphrase to the key file so
                  it also opens where there is no Windows Hello. Use 16+ characters; with a
                  passphrase the key file is no longer tied to this PC. On the lock screen,
                  USE PASSPHRASE opens the vault that way.
                  LAN sync: sync with the same vault on another of your computers, over your
                  own network only. Both must be unlocked with the same dpm-key and you type
                  the same sync password on both. One presses WAIT, the other types the first
                  one's address and presses CONNECT. Newer changes win; deletions arrive as
                  "in the trash". A backup is made first. DPM only listens while that window
                  is waiting, and refuses addresses outside the local network.
- LOCK (Ctrl+L)   lock now

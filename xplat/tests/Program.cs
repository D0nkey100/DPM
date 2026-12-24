// Console tests for the parts of DPM (Linux/macOS version) that have no user interface.
// Run:  dotnet run --project xplat\tests
// Everything is created in a fresh temporary folder and deleted afterwards. No real vault is touched.
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Dpm;

int passed = 0, failed = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) { passed++; Console.WriteLine("  ok    " + name); }
    else { failed++; Console.WriteLine("  FAIL  " + name + (detail.Length > 0 ? "   <" + detail + ">" : "")); }
}

string root = Path.Combine(Path.GetTempPath(), "dpm-xplat-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
string Dir(string name) { string d = Path.Combine(root, name); Directory.CreateDirectory(d); return d; }
const string Pass = "correct horse battery staple";

List<Entry> Sample() => new()
{
    new Entry { Site = "Example", Url = "https://example.com/login", Username = "ann@example.com", Password = "Tr0ub4dor&3xyz!", Notes = "first" },
    new Entry { Site = "Forum", Url = "forum.example.org", Username = "ann", Password = "another-Long-pw-91" },
    new Entry { Site = "Bank", Username = "12345", Password = "p@ss-ünïcode-密码" },
};
string Shape(IEnumerable<Entry> list) => string.Join("\n", list.OrderBy(e => e.Id, StringComparer.Ordinal).Select(e => JsonSerializer.Serialize(e)));

try
{
    Console.WriteLine("1. create vault -> lock -> unlock with passphrase");
    {
        string d = Dir("t1"), vault = Path.Combine(d, "data", "vault.dpm"), key = Path.Combine(d, "dpm-key.txt");
        UnlockResult made = VaultOps.Create(vault, key, Pass);
        Check("vault created", made.Ok && File.Exists(vault) && File.Exists(key), made.Error ?? "");
        KeyFile kf = KeyFile.Read(key);
        Check("new key file has a passphrase slot and no Hello part", kf.HasPassphrase && !kf.HasHello);
        var entries = Sample();
        VaultOps.Save(vault, made.VaultId, made.Secret!, entries);
        byte[] secretCopy = (byte[])made.Secret!.Clone();
        CryptographicOperations.ZeroMemory(made.Secret); // "lock"
        UnlockResult opened = VaultOps.Unlock(vault, key, Pass);
        Check("unlock with the passphrase", opened.Ok, opened.Error ?? "");
        Check("same secret comes back", opened.Ok && opened.Secret!.SequenceEqual(secretCopy));
        Check("same accounts come back", opened.Ok && Shape(opened.Entries) == Shape(entries));
        Check("vault id matches", opened.VaultId == made.VaultId && Vault.ReadVaultId(vault) == made.VaultId);
        Check("creating over an existing vault is refused", !VaultOps.Create(vault, key, Pass).Ok);

        Console.WriteLine("2. wrong input is refused");
        UnlockResult wrong = VaultOps.Unlock(vault, key, Pass + "x");
        Check("wrong passphrase refused", !wrong.Ok && wrong.Secret == null && wrong.Error == "Wrong passphrase.", wrong.Error ?? "");
        Check("empty passphrase refused", !VaultOps.Unlock(vault, key, "").Ok);
        Check("missing key file refused", VaultOps.Unlock(vault, Path.Combine(d, "nope.txt"), Pass).Error?.StartsWith("Key file not found") == true);
        Check("no key file chosen refused", !VaultOps.Unlock(vault, "", Pass).Ok);
        string junk = Path.Combine(d, "junk.txt");
        File.WriteAllText(junk, "this is not json");
        Check("a file that is no key file is refused", VaultOps.Unlock(vault, junk, Pass).Error == "The key file is damaged or is not a DPM key file.");
        string other = Path.Combine(d, "other-key.txt");
        KeyFile.ForPassphrase(RandomNumberGenerator.GetBytes(32), Guid.NewGuid(), Pass).Write(other);
        Check("key file of another vault refused", VaultOps.Unlock(vault, other, Pass).Error == "This key file belongs to a different vault.");
        // Right vault id, right passphrase, but a different secret inside: the vault itself must refuse.
        string forged = Path.Combine(d, "forged-key.txt");
        KeyFile.ForPassphrase(RandomNumberGenerator.GetBytes(32), made.VaultId, Pass).Write(forged);
        Check("key file with the wrong secret refused", VaultOps.Unlock(vault, forged, Pass).Error?.StartsWith("The vault could not be decrypted") == true);
        Check("passphrase rules: too short", VaultOps.CheckNewPassphrase("short", "short") != null);
        Check("passphrase rules: 11 characters refused, 12 accepted",
            VaultOps.CheckNewPassphrase("12345678901", "12345678901") != null && VaultOps.CheckNewPassphrase("123456789012", "123456789012") == null);
        Check("passphrase rules: both must match", VaultOps.CheckNewPassphrase("123456789012", "123456789013") != null);

        Console.WriteLine("4. recovery key");
        string recovery = RecoveryKey.Format(secretCopy);
        UnlockResult viaRecovery = VaultOps.UnlockWithRecoveryKey(vault, recovery);
        Check("recovery key opens the vault", viaRecovery.Ok && Shape(viaRecovery.Entries) == Shape(entries), viaRecovery.Error ?? "");
        Check("recovery key typed in lower case with spaces opens it", VaultOps.UnlockWithRecoveryKey(vault, recovery.ToLowerInvariant().Replace('-', ' ')).Ok);
        Check("wrong recovery key refused", VaultOps.UnlockWithRecoveryKey(vault, RecoveryKey.Format(RandomNumberGenerator.GetBytes(32))).Error == "That recovery key does not open this vault.");
        Check("malformed recovery key refused", VaultOps.UnlockWithRecoveryKey(vault, "ABCD-1234").Error == "A recovery key has 64 characters (0-9, A-F).");

        Console.WriteLine("7. changing the passphrase / new key file");
        const string pass2 = "a completely new passphrase";
        Check("change passphrase", VaultOps.WriteKeyFile(key, secretCopy, made.VaultId, pass2, replaceForeign: false) == null);
        Check("old passphrase no longer works", !VaultOps.Unlock(vault, key, Pass).Ok);
        Check("new passphrase works", VaultOps.Unlock(vault, key, pass2).Ok);
        Check("a foreign key file is not overwritten unasked",
            VaultOps.WriteKeyFile(other, secretCopy, made.VaultId, pass2, replaceForeign: false) != null && KeyFile.Read(other).VaultId != made.VaultId);
        Check("a foreign key file is replaced when confirmed",
            VaultOps.WriteKeyFile(other, secretCopy, made.VaultId, pass2, replaceForeign: true) == null && VaultOps.Unlock(vault, other, pass2).Ok);
        Check("writing into a folder that does not exist fails cleanly",
            VaultOps.WriteKeyFile(Path.Combine(d, "no-such-folder", "k.txt"), secretCopy, made.VaultId, pass2, false) != null);

        Console.WriteLine("10. backups and trash");
        string backups = Path.Combine(d, "data", "backups");
        VaultOps.Backup(vault, new[] { backups, "", null }, overwrite: false, new DateTime(2026, 5, 1));
        Check("daily backup written", File.Exists(Path.Combine(backups, "vault-2026-05-01.dpm")));
        Check("backup opens with the vault's key", Shape(Vault.Load(Path.Combine(backups, "vault-2026-05-01.dpm"), secretCopy)) == Shape(entries));
        for (int i = 0; i < 35; i++) VaultOps.Backup(vault, new[] { backups }, false, new DateTime(2026, 1, 1).AddDays(i));
        Check("only 30 daily backups are kept", Directory.GetFiles(backups, "vault-????-??-??.dpm").Length == 30);
        VaultOps.KeepBeforeRestore(vault, backups, DateTime.Now);
        Check("before-restore copy written", Directory.GetFiles(backups, "vault-before-restore-*.dpm").Length == 1);
        var withTrash = Sample();
        withTrash[0].Deleted = DateTime.UtcNow.AddDays(-31);
        withTrash[1].Deleted = DateTime.UtcNow.AddDays(-29);
        Check("trash older than 30 days is purged, newer kept", VaultOps.PurgeTrash(withTrash, DateTime.UtcNow) == 1 && withTrash.Count == 2);
        if (!OperatingSystem.IsWindows())
        {
            Check("vault file is 0600", File.GetUnixFileMode(vault) == (UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Check("data folder is 0700", File.GetUnixFileMode(Path.Combine(d, "data")) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
        }
    }

    Console.WriteLine("3. key file made by the Windows version (Windows Hello part + added passphrase slot)");
    {
        string d = Dir("t3"), vault = Path.Combine(d, "vault.dpm"), key = Path.Combine(d, "dpm-key.txt");
        var vaultId = Guid.NewGuid();
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        byte[] challenge = KeyFile.NewChallenge(), fakeSignature = RandomNumberGenerator.GetBytes(256); // stands in for the Hello signature
        var entries = Sample();
        Vault.Save(vault, vaultId, secret, entries); // exactly what the Windows app calls

        KeyFile win = KeyFile.Wrap(secret, vaultId, challenge, fakeSignature);
        win.Credential = KeyFile.NewCredentialName(vaultId);
        win.Write(key);
        UnlockResult noSlot = VaultOps.Unlock(vault, key, Pass);
        Check("Windows key file without a passphrase: clear message", !noSlot.Ok && noSlot.Error == VaultOps.NoPassphraseSlot, noSlot.Error ?? "");

        win.SetPassphrase(secret, Pass); // what "Set key file passphrase" does on Windows
        win.Write(key);
        KeyFile read = KeyFile.Read(key);
        Check("file offers both Hello and passphrase", read.HasHello && read.HasPassphrase);
        UnlockResult opened = VaultOps.Unlock(vault, key, Pass);
        Check("opens here with the passphrase", opened.Ok && opened.Secret!.SequenceEqual(secret), opened.Error ?? "");
        Check("accounts saved by the Windows code path read back", opened.Ok && Shape(opened.Entries) == Shape(entries));
        Check("wrong passphrase refused", !VaultOps.Unlock(vault, key, "not the passphrase!").Ok);

        // Changing the passphrase here must leave the Windows Hello part exactly as it was.
        const string pass2 = "changed on the linux machine";
        Check("passphrase changed from this side", VaultOps.WriteKeyFile(key, secret, vaultId, pass2, replaceForeign: false) == null);
        KeyFile after = KeyFile.Read(key);
        Check("Hello part untouched (same wrapped key, salt, challenge, credential)",
            after.Wrapped == read.Wrapped && after.Salt == read.Salt && after.Nonce == read.Nonce && after.Challenge == read.Challenge && after.Credential == read.Credential);
        Check("Hello part still unwraps with the same signature", after.Unwrap(fakeSignature).SequenceEqual(secret));
        Check("new passphrase opens, old one does not", VaultOps.Unlock(vault, key, pass2).Ok && !VaultOps.Unlock(vault, key, Pass).Ok);

        // And the other direction: a vault + key file made here, read with the calls the Windows app uses.
        string d2 = Dir("t3b"), vault2 = Path.Combine(d2, "vault.dpm"), key2 = Path.Combine(d2, "dpm-key.txt");
        UnlockResult made = VaultOps.Create(vault2, key2, Pass);
        VaultOps.Save(vault2, made.VaultId, made.Secret!, entries);
        KeyFile k2 = KeyFile.Read(key2);
        byte[]? s2 = k2.UnwrapWithPassphrase(Pass);
        Check("vault made here opens with the Windows calls (KeyFile.Read, UnwrapWithPassphrase, Vault.Load)",
            s2 != null && k2.VaultId == Vault.ReadVaultId(vault2) && Shape(Vault.Load(vault2, s2)) == Shape(entries));
    }

    Console.WriteLine("5. where the data folder goes");
    {
        string C(OsKind os, string exe, bool exists, bool writable, string? env, string? home, string? xdg = null, string? appData = null, bool installed = false) =>
            DataLocation.Choose(os, exe, exists, writable, env, home, xdg, appData, installed);
        Check("linux: data folder beside the program wins", C(OsKind.Linux, "/opt/dpm", true, false, null, "/home/ann") == "/opt/dpm/data");
        Check("linux: data folder beside the program wins even with DPM_PORTABLE=0", C(OsKind.Linux, "/opt/dpm", true, true, "0", "/home/ann") == "/opt/dpm/data");
        Check("linux: writable program folder is portable", C(OsKind.Linux, "/media/usb/dpm/", false, true, null, "/home/ann") == "/media/usb/dpm/data");
        Check("linux: DPM_PORTABLE=0 -> ~/.local/share/dpm", C(OsKind.Linux, "/home/ann/apps", false, true, "0", "/home/ann") == "/home/ann/.local/share/dpm");
        Check("linux: DPM_PORTABLE=1 behaves like unset", C(OsKind.Linux, "/home/ann/apps", false, true, "1", "/home/ann") == "/home/ann/apps/data");
        Check("linux: read-only program folder -> ~/.local/share/dpm", C(OsKind.Linux, "/usr/bin", false, false, null, "/home/ann") == "/home/ann/.local/share/dpm");
        Check("linux: XDG_DATA_HOME is used", C(OsKind.Linux, "/usr/bin", false, false, null, "/home/ann", "/home/ann/xdg") == "/home/ann/xdg/dpm");
        Check("linux: relative XDG_DATA_HOME is ignored", C(OsKind.Linux, "/usr/bin", false, false, null, "/home/ann", "xdg") == "/home/ann/.local/share/dpm");
        Check("linux: installed copy (install.sh marker) never keeps data beside the program",
            C(OsKind.Linux, "/home/ann/.local/share/dpm-app", false, true, null, "/home/ann", installed: true) == "/home/ann/.local/share/dpm"
            && C(OsKind.Linux, "/home/ann/.local/share/dpm-app", true, true, "1", "/home/ann", installed: true) == "/home/ann/.local/share/dpm");
        Check("linux: no home known -> beside the program", C(OsKind.Linux, "/usr/bin", false, false, null, null) == "/usr/bin/data");
        Check("macos: writable program folder is portable", C(OsKind.MacOS, "/Volumes/USB/dpm", false, true, null, "/Users/ann") == "/Volumes/USB/dpm/data");
        Check("macos: read-only program folder -> Application Support", C(OsKind.MacOS, "/usr/local/bin", false, false, null, "/Users/ann") == "/Users/ann/Library/Application Support/DPM");
        Check("macos: DPM_PORTABLE=0 -> Application Support", C(OsKind.MacOS, "/Users/ann/Downloads", false, true, "0", "/Users/ann") == "/Users/ann/Library/Application Support/DPM");
        Check("macos: inside an .app bundle -> Application Support, never the bundle",
            C(OsKind.MacOS, "/Users/ann/Applications/DPM.app/Contents/MacOS/", false, true, null, "/Users/ann") == "/Users/ann/Library/Application Support/DPM"
            && C(OsKind.MacOS, "/Applications/DPM.app/Contents/MacOS", true, true, "1", "/Users/ann") == "/Users/ann/Library/Application Support/DPM");
        Check("windows: writable program folder is portable", C(OsKind.Windows, @"C:\Tools\dpm\", false, true, null, @"C:\Users\ann", null, @"C:\Users\ann\AppData\Roaming") == @"C:\Tools\dpm\data");
        Check("windows: data folder beside the program wins", C(OsKind.Windows, @"C:\Program Files\dpm", true, false, "0", @"C:\Users\ann", null, @"C:\Users\ann\AppData\Roaming") == @"C:\Program Files\dpm\data");
        Check("windows: read-only program folder -> %APPDATA%\\DPM", C(OsKind.Windows, @"C:\Program Files\dpm", false, false, null, @"C:\Users\ann", null, @"C:\Users\ann\AppData\Roaming") == @"C:\Users\ann\AppData\Roaming\DPM");
        Check("the real lookup returns a full path", Path.IsPathFullyQualified(DataLocation.Find()));
    }

    Console.WriteLine("6. LAN sync between two instances over 127.0.0.1");
    {
        var vaultId = Guid.NewGuid();
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        var shared = Sample();
        List<Entry> Copy(List<Entry> l) => JsonSerializer.Deserialize<List<Entry>>(JsonSerializer.Serialize(l))!;
        List<Entry> a = Copy(shared), b = Copy(shared);
        // A: edits one account, adds one, deletes one. B: changes another password, adds a different one.
        a[0].Notes = "edited on A"; a[0].Updated = DateTime.UtcNow.AddMinutes(1);
        a.Add(new Entry { Site = "OnlyOnA", Username = "a", Password = "aaaaaaaaaaaa1!" });
        a[2].Deleted = DateTime.UtcNow.AddMinutes(2);
        b[1].ChangePassword("changed-on-B-123456"); b[1].Updated = DateTime.UtcNow.AddMinutes(3);
        b.Add(new Entry { Site = "OnlyOnB", Username = "b", Password = "bbbbbbbbbbbb2?" });

        int port = FreePort();
        byte[] keyA = Sync.AuthKey(secret, vaultId, "sync-password"), keyB = Sync.AuthKey(secret, vaultId, "sync-password");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var log = new List<string>();
        Task<List<Entry>> host = Task.Run(() => Sync.Host(keyA, vaultId, port, a.ToList(), log.Add, cts.Token, IPAddress.Loopback));
        List<Entry>? fromA = null;
        for (int attempt = 0; attempt < 40 && fromA == null; attempt++)
        {
            try { fromA = await Sync.Connect("127.0.0.1", port, keyB, vaultId, b.ToList(), cts.Token); }
            catch (SyncException) when (attempt < 39 && !host.IsCompleted) { await Task.Delay(100); } // the listener was not up yet
        }
        List<Entry> fromB = await host;
        Check("both sides received the other's accounts", fromA != null && fromA.Count == a.Count && fromB.Count == b.Count);
        MergeResult ra = Sync.Merge(a, fromB), rb = Sync.Merge(b, fromA!);
        Check("vaults are equal after the merge", Shape(a) == Shape(b), $"A={a.Count} B={b.Count}");
        Check("both hold all 5 accounts", a.Count == 5 && b.Count == 5);
        Check("A's edit, B's new password and A's deletion all survived on both",
            b.Single(e => e.Id == shared[0].Id).Notes == "edited on A"
            && a.Single(e => e.Id == shared[1].Id).Password == "changed-on-B-123456" && a.Single(e => e.Id == shared[1].Id).History.Count == 1
            && b.Single(e => e.Id == shared[2].Id).Deleted != null);
        Check("merge counts", ra.Added == 1 && rb.Added == 1 && ra.Updated == 1 && rb.Updated == 2, $"A:{ra} B:{rb}");

        // Wrong sync password: nothing is handed over.
        int port2 = FreePort();
        byte[] keyWrong = Sync.AuthKey(secret, vaultId, "another-password");
        using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task<List<Entry>> host2 = Task.Run(() => Sync.Host(keyA, vaultId, port2, a.ToList(), _ => { }, cts2.Token, IPAddress.Loopback));
        bool refused = false;
        for (int attempt = 0; attempt < 40; attempt++)
        {
            try { await Sync.Connect("127.0.0.1", port2, keyWrong, vaultId, b.ToList(), cts2.Token); break; }
            catch (SyncException ex) when (ex.Message.StartsWith("Could not reach")) { await Task.Delay(100); }
            catch (SyncException) { refused = true; break; }
        }
        cts2.Cancel();
        try { await host2; } catch (OperationCanceledException) { } catch (SyncException) { }
        Check("wrong sync password is refused", refused && !host2.IsCompletedSuccessfully);
        bool outside = false;
        try { await Sync.Connect("8.8.8.8", port, keyB, vaultId, b, CancellationToken.None); } catch (SyncException) { outside = true; }
        Check("an address outside the local network is never dialled", outside);
    }

    Console.WriteLine("8. settings.json is checked before use");
    {
        string d = Dir("t8"), path = Path.Combine(d, "settings.json");
        Settings none = AppSettings.Load(path);
        Check("no settings file: no key path assumed", none.KeyPath == "" && none.ExtraBackupDir == "");
        File.WriteAllText(path, """{"KeyPath":null,"ExtraBackupDir":null,"Theme":null,"GenLength":100000,"BackgroundFolders":[null],"BackgroundPositions":[null]}""");
        Settings bad = AppSettings.Load(path);
        Check("nulls and wild numbers are repaired", bad.KeyPath == "" && bad.ExtraBackupDir == "" && bad.Theme == "" && bad.GenLength == 64);
        File.WriteAllText(path, """{"KeyPath":"relative/key.txt","GenLength":-5,"Theme":"Violet"}""");
        Settings rel = AppSettings.Load(path);
        Check("relative key path dropped, length clamped, theme kept", rel.KeyPath == "" && rel.GenLength == 8 && rel.Theme == "Violet");
        File.WriteAllText(path, "{ this is not json");
        Check("damaged settings file falls back to defaults", AppSettings.Load(path).KeyPath == "");
        string real = Path.Combine(d, "dpm-key.txt");
        var s = new Settings { KeyPath = real, Theme = "Ice blue", FoldGroups = true };
        AppSettings.Save(path, s);
        Settings back = AppSettings.Load(path);
        Check("settings round-trip", back.KeyPath == real && back.Theme == "Ice blue" && back.FoldGroups);
        Check("the Windows default key path is not taken over", AppSettings.Validate(new Settings()).KeyPath == "");
        if (OperatingSystem.IsWindows())
            Check("network share paths are dropped", AppSettings.CleanPath(@"\\server\share\key.txt") == "");
        else
        {
            Check("a Windows drive path means nothing here", AppSettings.CleanPath(@"F:\dpm-key.txt") == "");
            Check("settings.json is 0600", File.GetUnixFileMode(path) == (UnixFileMode.UserRead | UnixFileMode.UserWrite));
        }
    }

    Console.WriteLine("9. import preview");
    {
        string d = Dir("t9"), csv = Path.Combine(d, "export.csv");
        File.WriteAllText(csv,
            "name,url,username,password\n" +
            "Example,https://example.com/login,ann@example.com,Tr0ub4dor&3xyz!\n" +   // exact duplicate of the vault
            "Example,https://example.com/login,ann@example.com,a-different-password\n" + // conflict
            "Shop,https://shop.example.net,ann,shop-password-1\n" +                     // new
            "Shop,https://shop.example.net,ann,shop-password-2\n");                     // twice in file
        var vault = Sample();
        ImportResult found = Importer.FromFile(csv);
        var (rows, dupes) = ImportPlan.Build(vault, found);
        Check("statuses: 1 duplicate left out, CONFLICT, NEW, TWICE IN FILE",
            dupes == 1 && rows.Select(r => r.Status).SequenceEqual(new[] { "CONFLICT", "NEW", "TWICE IN FILE" }),
            dupes + " / " + string.Join(",", rows.Select(r => r.Status)));
        rows[0].Cycle(); // ADD AS NEW -> UPDATE OLD
        rows[2].Cycle(); // ADD AS NEW -> SKIP (no vault account to update)
        Check("row actions cycle", rows[0].ActionText == "UPDATE OLD" && rows[1].ActionText == "ADD" && rows[2].ActionText == "SKIP");
        DateTime stamp = DateTime.UtcNow;
        var (added, updated) = ImportPlan.Apply(vault, rows, "export.csv", stamp);
        Check("applied: 1 added, 1 updated, old password kept in history",
            added == 1 && updated == 1 && vault.Count == 4 && vault[0].Password == "a-different-password" && vault[0].History.Single().Password == "Tr0ub4dor&3xyz!");
        var batches = ImportBatch.Find(vault);
        Check("the import can be found again to undo it", batches.Any(b => b.When == stamp && b.Source == "export.csv" && b.Entries.Count == 1));
    }
}
finally
{
    try { Directory.Delete(root, true); } catch { }
}

Console.WriteLine();
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static int FreePort()
{
    var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
    l.Start();
    int port = ((IPEndPoint)l.LocalEndpoint).Port;
    l.Stop();
    return port;
}

using System.Security.Cryptography;

namespace Dpm;

/// <summary>What an unlock attempt gave: the vault secret and the accounts, or the reason it failed.</summary>
public sealed class UnlockResult
{
    public byte[]? Secret { get; init; }
    public Guid VaultId { get; init; }
    public List<Entry> Entries { get; init; } = new();
    public string? Error { get; init; }
    public bool Ok => Secret != null;
    public static UnlockResult Fail(string why) => new() { Error = why };
}

/// <summary>
/// Opening, creating and saving the vault with a key file + passphrase. No user interface in here, so the
/// test program runs exactly the code the lock screen runs. The slow calls (passphrase stretching) are meant
/// to be run off the UI thread.
/// </summary>
public static class VaultOps
{
    public const int MinPassphrase = 12;

    public const string NoPassphraseSlot =
        "This key file has no passphrase yet. On the Windows PC use MENU > Set key file passphrase.";

    /// <summary>Text for an error that is safe to show: file-system errors in full, anything else by its type only
    /// (other messages could quote what was being read).</summary>
    public static string Describe(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException ? ex.Message : ex.GetType().Name;

    public static UnlockResult Unlock(string vaultPath, string keyPath, string passphrase)
    {
        byte[]? secret = null;
        try
        {
            if (string.IsNullOrWhiteSpace(keyPath)) return UnlockResult.Fail("Choose your key file first (BROWSE).");
            if (!File.Exists(keyPath)) return UnlockResult.Fail($"Key file not found at {keyPath}. Insert the key drive.");
            KeyFile kf;
            try { kf = KeyFile.Read(keyPath); }
            catch { return UnlockResult.Fail("The key file is damaged or is not a DPM key file."); }

            Guid vaultId = Vault.ReadVaultId(vaultPath);
            if (kf.VaultId != vaultId) return UnlockResult.Fail("This key file belongs to a different vault.");
            if (!kf.HasPassphrase) return UnlockResult.Fail(NoPassphraseSlot);
            if (passphrase.Length == 0) return UnlockResult.Fail("Type the passphrase of the key file.");

            secret = kf.UnwrapWithPassphrase(passphrase);
            if (secret == null) return UnlockResult.Fail("Wrong passphrase.");
            List<Entry> entries = Importer.Clean(Vault.Load(vaultPath, secret), trusted: true);
            var ok = new UnlockResult { Secret = secret, VaultId = vaultId, Entries = entries };
            secret = null; // handed over
            return ok;
        }
        catch (CryptographicException) { return UnlockResult.Fail("The vault could not be decrypted (wrong key or damaged vault file)."); }
        catch (Exception ex) { return UnlockResult.Fail("Unlock failed: " + Describe(ex)); }
        finally { if (secret != null) CryptographicOperations.ZeroMemory(secret); } // never leave the key lying in memory after a failure
    }

    public static UnlockResult UnlockWithRecoveryKey(string vaultPath, string text)
    {
        byte[]? secret = RecoveryKey.Parse(text);
        if (secret == null) return UnlockResult.Fail("A recovery key has 64 characters (0-9, A-F).");
        try
        {
            Guid vaultId = Vault.ReadVaultId(vaultPath);
            List<Entry> entries = Importer.Clean(Vault.Load(vaultPath, secret), trusted: true);
            var ok = new UnlockResult { Secret = secret, VaultId = vaultId, Entries = entries };
            secret = null;
            return ok;
        }
        catch (CryptographicException) { return UnlockResult.Fail("That recovery key does not open this vault."); }
        catch (Exception ex) { return UnlockResult.Fail("Unlock failed: " + Describe(ex)); }
        finally { if (secret != null) CryptographicOperations.ZeroMemory(secret); }
    }

    /// <summary>Null when the two typed passphrases are acceptable, else what is wrong with them.</summary>
    public static string? CheckNewPassphrase(string first, string second)
    {
        if (first.Length < MinPassphrase) return $"The passphrase must have at least {MinPassphrase} characters.";
        if (first != second) return "The two passphrases are not the same.";
        return null;
    }

    /// <summary>
    /// Makes a new vault: a random 256-bit secret, a passphrase-only key file at keyPath, and an empty vault file.
    /// The key file is written and checked first; the vault file is only created when that worked.
    /// </summary>
    public static UnlockResult Create(string vaultPath, string keyPath, string passphrase)
    {
        if (File.Exists(vaultPath)) return UnlockResult.Fail("There is already a vault here.");
        var vaultId = Guid.NewGuid();
        byte[] secret = RandomNumberGenerator.GetBytes(32);
        try
        {
            string? err = WriteKeyFile(keyPath, secret, vaultId, passphrase, replaceForeign: true);
            if (err != null) { CryptographicOperations.ZeroMemory(secret); return UnlockResult.Fail(err); }
            Save(vaultPath, vaultId, secret, new());
            return new UnlockResult { Secret = secret, VaultId = vaultId };
        }
        catch (Exception ex)
        {
            CryptographicOperations.ZeroMemory(secret);
            return UnlockResult.Fail("Setup failed: " + Describe(ex));
        }
    }

    /// <summary>
    /// Puts the passphrase way in into the key file at keyPath. A key file of this vault that is already there
    /// keeps everything else it holds (its Windows Hello part), so Windows can go on using the same file.
    /// With no file there, a passphrase-only key file is made. A key file of another vault is only replaced
    /// when replaceForeign is set. Returns null when it worked, else the reason; the previous file is
    /// untouched after a failure.
    /// </summary>
    public static string? WriteKeyFile(string keyPath, byte[] secret, Guid vaultId, string passphrase, bool replaceForeign)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(keyPath)) return "Choose where the key file goes first.";
            string? dir = Path.GetDirectoryName(Path.GetFullPath(keyPath));
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return "That folder is not available. Insert the USB drive or fix the path.";
            if (Directory.Exists(keyPath)) return "That is a folder. Add a file name, for example dpm-key.txt.";

            KeyFile? kf = null;
            if (File.Exists(keyPath))
            {
                KeyFile? old = null;
                try { old = KeyFile.Read(keyPath); } catch { /* not a key file: treated like one of another vault */ }
                if (old != null && old.VaultId == vaultId) kf = old;
                else if (!replaceForeign) return "The file at that place is not a key file of this vault. Choose another place.";
            }
            if (kf != null) kf.SetPassphrase(secret, passphrase);
            else kf = KeyFile.ForPassphrase(secret, vaultId, passphrase);

            // Prove the new slot opens before the file on disk is touched.
            byte[]? check = kf.UnwrapWithPassphrase(passphrase);
            bool same = check != null && CryptographicOperations.FixedTimeEquals(check, secret);
            if (check != null) CryptographicOperations.ZeroMemory(check);
            if (!same) return "The key file could not be made (the passphrase check failed). Nothing was changed.";

            kf.Write(keyPath); // written beside the old file, read back, then swapped in
            Secure.File(keyPath);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException
                                       or ArgumentException or NotSupportedException)
        {
            return "The key file could not be written (" + Describe(ex) + "). The previous key file, if there was one, still works.";
        }
    }

    /// <summary>Saves the vault and keeps the file (and the .bak copy the save leaves) readable by the owner only.</summary>
    public static void Save(string vaultPath, Guid vaultId, byte[] secret, List<Entry> entries)
    {
        if (Path.GetDirectoryName(vaultPath) is { Length: > 0 } dir) Secure.Dir(dir);
        Vault.Save(vaultPath, vaultId, secret, entries);
        Secure.File(vaultPath);
        Secure.File(vaultPath + ".bak");
    }

    /// <summary>Accounts that have sat in the trash for 30 days are removed for good. Returns how many.</summary>
    public static int PurgeTrash(List<Entry> all, DateTime nowUtc) =>
        all.RemoveAll(x => x.Deleted is { } d && nowUtc - d > TimeSpan.FromDays(30));

    /// <summary>
    /// Keeps one copy of the (encrypted) vault file per day, 30 days back, in each of the given folders.
    /// The copies need the same key as the vault, so they are safe to store anywhere.
    /// </summary>
    public static void Backup(string vaultPath, IEnumerable<string?> dirs, bool overwrite, DateTime now)
    {
        if (!File.Exists(vaultPath)) return;
        string name = $"vault-{now:yyyy-MM-dd}.dpm";
        foreach (string dir in dirs.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d!))
        {
            try
            {
                Secure.Dir(dir);
                string target = Path.Combine(dir, name);
                if (overwrite || !File.Exists(target)) { File.Copy(vaultPath, target, true); Secure.File(target); }
                foreach (string old in Directory.GetFiles(dir, "vault-????-??-??.dpm").OrderByDescending(f => f).Skip(30))
                    File.Delete(old);
            }
            catch { /* a missing drive must never stop the app from locking or closing */ }
        }
    }

    /// <summary>Copies the current vault aside before a backup replaces it. Keeps the five newest such copies.</summary>
    public static void KeepBeforeRestore(string vaultPath, string backupDir, DateTime now)
    {
        Secure.Dir(backupDir);
        foreach (string old in Directory.GetFiles(backupDir, "vault-before-restore-*.dpm").OrderByDescending(f => f).Skip(4)) File.Delete(old);
        string target = Path.Combine(backupDir, $"vault-before-restore-{now:yyyy-MM-dd-HHmmss}.dpm");
        File.Copy(vaultPath, target, true);
        Secure.File(target);
    }
}

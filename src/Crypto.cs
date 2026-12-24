using System.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace Dpm;

/// <summary>
/// The vault file: every entry, encrypted as one AES-256-GCM blob.
/// Layout: "DPM1" | vaultId(16) | nonce(12) | tag(16) | ciphertext.
/// The first 20 bytes are authenticated, so they cannot be swapped.
/// </summary>
public static class Vault
{
    static readonly byte[] Magic = "DPM1"u8.ToArray();
    const int HeaderLen = 20, NonceLen = 12, TagLen = 16;

    static byte[] VaultKey(byte[] secret) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, null, "dpm/vault/v1"u8.ToArray());

    public static void Save(string path, Guid vaultId, byte[] secret, List<Entry> entries)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(entries);
        byte[] key = VaultKey(secret);
        try
        {
            var blob = new byte[HeaderLen + NonceLen + TagLen + plain.Length];
            Magic.CopyTo(blob, 0);
            vaultId.ToByteArray().CopyTo(blob, 4);
            RandomNumberGenerator.Fill(blob.AsSpan(HeaderLen, NonceLen));
            using (var aes = new AesGcm(key, TagLen))
                aes.Encrypt(blob.AsSpan(HeaderLen, NonceLen), plain,
                    blob.AsSpan(HeaderLen + NonceLen + TagLen),
                    blob.AsSpan(HeaderLen + NonceLen, TagLen),
                    blob.AsSpan(0, HeaderLen));

            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, blob);
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
            else File.Move(tmp, path);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static Guid ReadVaultId(string path)
    {
        using var f = File.OpenRead(path);
        var head = new byte[HeaderLen];
        if (f.Read(head, 0, HeaderLen) != HeaderLen || !head.AsSpan(0, 4).SequenceEqual(Magic))
            throw new InvalidDataException("Not a DPM vault file.");
        return new Guid(head.AsSpan(4, 16));
    }

    /// <summary>Throws CryptographicException if the secret is wrong or the file was altered.</summary>
    public static List<Entry> Load(string path, byte[] secret)
    {
        byte[] blob = File.ReadAllBytes(path);
        if (blob.Length < HeaderLen + NonceLen + TagLen || !blob.AsSpan(0, 4).SequenceEqual(Magic))
            throw new InvalidDataException("Not a DPM vault file.");
        byte[] key = VaultKey(secret);
        var plain = new byte[blob.Length - HeaderLen - NonceLen - TagLen];
        try
        {
            using (var aes = new AesGcm(key, TagLen))
                aes.Decrypt(blob.AsSpan(HeaderLen, NonceLen),
                    blob.AsSpan(HeaderLen + NonceLen + TagLen),
                    blob.AsSpan(HeaderLen + NonceLen, TagLen),
                    plain, blob.AsSpan(0, HeaderLen));
            return JsonSerializer.Deserialize<List<Entry>>(plain) ?? new();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            CryptographicOperations.ZeroMemory(key);
        }
    }
}

/// <summary>
/// The text document that lives on the key drive. It holds the 256-bit vault secret,
/// encrypted with a key derived from a Windows Hello signature. Without Hello on the
/// PC that created it, the file is just noise.
/// </summary>
public class KeyFile
{
    public string About { get; set; } =
        "DPM key file. Needs Windows Hello on the PC that created it. Do not edit or delete.";
    public int Version { get; set; } = 1;
    public Guid VaultId { get; set; }
    public string Challenge { get; set; } = "";
    public string Salt { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string Wrapped { get; set; } = "";
    /// <summary>Name of the Windows Hello key that opens this file. Empty in files made by older versions.</summary>
    public string Credential { get; set; } = "";

    /// <summary>Further ways to open this file, besides Windows Hello. Each one wraps the same vault secret.</summary>
    public List<KeySlot> Slots { get; set; } = new();

    public bool HasHello => Wrapped.Length > 0;
    public bool HasPassphrase => Slots.Any(s => s.Type == KeySlot.Passphrase);

    const int PassIterations = 1_000_000;

    static byte[] SlotAad(Guid vaultId) => vaultId.ToByteArray().Concat("dpm/slot/passphrase/v1"u8.ToArray()).ToArray();

    static byte[] PassKey(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase.Normalize(NormalizationForm.FormC)), salt, iterations, HashAlgorithmName.SHA512, 32);

    /// <summary>
    /// Adds (or replaces) the passphrase way in. Works on Windows, Linux and macOS alike, which Windows
    /// Hello does not. It is not tied to one computer: whoever has this file, the vault and the
    /// passphrase can open the vault, so the passphrase has to be long.
    /// </summary>
    public void SetPassphrase(byte[] secret, string passphrase)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(32), nonce = RandomNumberGenerator.GetBytes(12);
        byte[] key = PassKey(passphrase, salt, PassIterations);
        var ct = new byte[secret.Length];
        var tag = new byte[16];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, secret, ct, tag, SlotAad(VaultId));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        Slots.RemoveAll(s => s.Type == KeySlot.Passphrase);
        Slots.Add(new KeySlot
        {
            Type = KeySlot.Passphrase, Kdf = "pbkdf2-sha512", Iterations = PassIterations,
            Salt = Convert.ToBase64String(salt), Nonce = Convert.ToBase64String(nonce),
            Wrapped = Convert.ToBase64String(ct.Concat(tag).ToArray()),
        });
    }

    public void RemovePassphrase() => Slots.RemoveAll(s => s.Type == KeySlot.Passphrase);

    /// <summary>A key file with no Windows Hello part, for computers without it (Linux, macOS).</summary>
    public static KeyFile ForPassphrase(byte[] secret, Guid vaultId, string passphrase)
    {
        var k = new KeyFile { VaultId = vaultId, About = "DPM key file. Opens with its passphrase. Do not edit or delete." };
        k.SetPassphrase(secret, passphrase);
        return k;
    }

    /// <summary>The vault secret, or null when the passphrase is wrong or this file has no passphrase. Slow on purpose.</summary>
    public byte[]? UnwrapWithPassphrase(string passphrase)
    {
        foreach (KeySlot slot in Slots.Where(s => s.Type == KeySlot.Passphrase && s.Kdf == "pbkdf2-sha512"))
        {
            byte[]? key = null;
            var secret = new byte[32];
            try
            {
                byte[] wrapped = Convert.FromBase64String(slot.Wrapped);
                if (wrapped.Length != 48) continue;
                key = PassKey(passphrase, Convert.FromBase64String(slot.Salt), slot.Iterations);
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(Convert.FromBase64String(slot.Nonce), wrapped.AsSpan(0, 32), wrapped.AsSpan(32, 16), secret, SlotAad(VaultId));
                return secret;
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException) { CryptographicOperations.ZeroMemory(secret); }
            finally { if (key != null) CryptographicOperations.ZeroMemory(key); }
        }
        return null;
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The name older versions used: one fixed name per vault.</summary>
    public static string CredentialName(Guid vaultId) => "DPM-" + vaultId.ToString("N");

    /// <summary>
    /// A fresh name for a new key file. Every key file gets its own Windows Hello key, so making a new
    /// file never touches the key behind the old one until the new file is proven to work.
    /// </summary>
    public static string NewCredentialName(Guid vaultId) =>
        CredentialName(vaultId) + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();

    /// <summary>The Windows Hello key this file needs. A name that is not ours (edited file) falls back to the old one.</summary>
    public string CredentialToUse()
    {
        string legacy = CredentialName(VaultId);
        return Credential.StartsWith(legacy + "-", StringComparison.Ordinal) && Credential.Length <= legacy.Length + 20 ? Credential : legacy;
    }

    public static byte[] NewChallenge() => RandomNumberGenerator.GetBytes(32);

    static byte[] WrapKey(byte[] signature, byte[] salt) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, signature, 32, salt, "dpm/keywrap/v1"u8.ToArray());

    public static KeyFile Wrap(byte[] secret, Guid vaultId, byte[] challenge, byte[] signature)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(32);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] key = WrapKey(signature, salt);
        var ct = new byte[secret.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
            aes.Encrypt(nonce, secret, ct, tag, vaultId.ToByteArray());
        CryptographicOperations.ZeroMemory(key);
        return new KeyFile
        {
            VaultId = vaultId,
            Challenge = Convert.ToBase64String(challenge),
            Salt = Convert.ToBase64String(salt),
            Nonce = Convert.ToBase64String(nonce),
            Wrapped = Convert.ToBase64String(ct.Concat(tag).ToArray()),
        };
    }

    /// <summary>Throws CryptographicException if the signature is not the one used to wrap.</summary>
    public byte[] Unwrap(byte[] signature)
    {
        byte[] wrapped = Convert.FromBase64String(Wrapped);
        if (wrapped.Length != 48) throw new InvalidDataException("Key file is damaged.");
        byte[] key = WrapKey(signature, Convert.FromBase64String(Salt));
        var secret = new byte[32];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(Convert.FromBase64String(Nonce), wrapped.AsSpan(0, 32), wrapped.AsSpan(32, 16),
                secret, VaultId.ToByteArray());
            return secret;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public byte[] ChallengeBytes() => Convert.FromBase64String(Challenge);

    /// <summary>
    /// Writes the file beside its final place first and only then swaps it in, so a failed or
    /// interrupted write (drive pulled, disk full) leaves the previous key file untouched.
    /// </summary>
    public void Write(string path)
    {
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(JsonSerializer.SerializeToUtf8Bytes(this, Json));
            fs.Flush(flushToDisk: true);
        }
        KeyFile check = Read(tmp); // must read back before it replaces anything
        if (check.Wrapped != Wrapped || check.Salt != Salt || check.Slots.Count != Slots.Count) throw new IOException("The key file did not read back correctly.");
        File.Move(tmp, path, overwrite: true);
    }

    public static KeyFile Read(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > 64 * 1024) throw new InvalidDataException("That is not a DPM key file.");
        KeyFile k;
        try { k = JsonSerializer.Deserialize<KeyFile>(File.ReadAllText(path)) ?? throw new InvalidDataException("Key file is empty."); }
        catch (JsonException) { throw new InvalidDataException("That is not a DPM key file, or it is damaged."); }
        if (k.Version != 1) throw new InvalidDataException("This key file was made by a newer version of DPM.");
        k.Challenge ??= ""; k.Salt ??= ""; k.Nonce ??= ""; k.Wrapped ??= ""; k.Credential ??= "";
        // Extra ways in come from the file too: drop anything malformed, and refuse work factors chosen to
        // stall the app (or to be trivially weak).
        k.Slots = (k.Slots ?? new()).Where(s => s != null && s.Type != null && s.Kdf != null && s.Salt != null && s.Nonce != null
            && s.Wrapped != null && s.Iterations is >= 100_000 and <= 20_000_000).Take(8).ToList();
        return k;
    }
}

/// <summary>One extra way to open a key file.</summary>
public class KeySlot
{
    public const string Passphrase = "passphrase";
    public string Type { get; set; } = "";
    public string Kdf { get; set; } = "";
    public int Iterations { get; set; }
    public string Salt { get; set; } = "";
    public string Nonce { get; set; } = "";
    public string Wrapped { get; set; } = "";
}

public static class RecoveryKey
{
    public static string Format(byte[] secret) =>
        string.Join("-", Convert.ToHexString(secret).Chunk(4).Select(c => new string(c)));

    public static byte[]? Parse(string text)
    {
        string hex = new(text.Where(Uri.IsHexDigit).ToArray());
        return hex.Length == 64 ? Convert.FromHexString(hex) : null;
    }
}

public static class PasswordGen
{
    const string Lower = "abcdefghijklmnopqrstuvwxyz";
    const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    const string Digits = "0123456789";
    const string Symbols = "!@#$%^&*()-_=+[]{};:,.?";

    public static string Generate(int length, bool lower, bool upper, bool digits, bool symbols)
    {
        var sets = new List<string>();
        if (lower) sets.Add(Lower);
        if (upper) sets.Add(Upper);
        if (digits) sets.Add(Digits);
        if (symbols) sets.Add(Symbols);
        if (sets.Count == 0) sets.Add(Lower);
        length = Math.Max(length, sets.Count);
        string all = string.Concat(sets);
        while (true)
        {
            var chars = new char[length];
            for (int i = 0; i < length; i++) chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
            // Keep only results that use every chosen character type.
            if (sets.All(s => chars.Any(s.Contains))) return new string(chars);
        }
    }
}

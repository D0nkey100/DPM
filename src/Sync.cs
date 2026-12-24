using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dpm;

public class SyncException : Exception
{
    public SyncException(string message) : base(message) { }
}

/// <summary>What a merge changed in the local vault.</summary>
public record MergeResult(int Added, int Updated, int Unchanged);

/// <summary>
/// Sync between two copies of the same vault over the local network.
///
/// Both computers must hold the same vault secret (the dpm-key) and the user types the same sync
/// password on both. Nothing is readable or acceptable without both:
///   authKey   = HKDF(secret || PBKDF2(password))            - never sent
///   session   = HKDF(authKey || ECDH(ephemeral keys), salt = hash of the whole handshake)
/// The ephemeral ECDH exchange means recorded traffic stays unreadable even if the key leaks later.
/// Every message after the handshake is AES-256-GCM with a per-direction key and a counter nonce.
/// Only addresses on the local network are accepted or dialled; nothing here can reach the internet.
/// </summary>
public static class Sync
{
    public const int DefaultPort = 47600;
    const int MaxFrame = 64 * 1024 * 1024;
    static readonly byte[] Magic = "DPMS1"u8.ToArray();
    static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(20);
    const string Mismatch = "The other computer did not accept this. Check that both use the same sync password and the same dpm-key (same vault).";

    /// <summary>The long-term authentication key for one sync session. Slow on purpose (password stretching).</summary>
    public static byte[] AuthKey(byte[] secret, Guid vaultId, string password)
    {
        byte[] stretched = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)),
            vaultId.ToByteArray(), 300_000, HashAlgorithmName.SHA256, 32);
        byte[] ikm = secret.Concat(stretched).ToArray();
        try { return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, vaultId.ToByteArray(), "dpm/sync/auth/v1"u8.ToArray()); }
        finally { CryptographicOperations.ZeroMemory(ikm); CryptographicOperations.ZeroMemory(stretched); }
    }

    // ---------- network ----------

    /// <summary>True for addresses that can only be on the local network (private ranges, link-local, loopback).</summary>
    public static bool IsLocal(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        if (a.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }
        return a.IsIPv6LinkLocal || a.IsIPv6UniqueLocal;
    }

    /// <summary>This computer's addresses on the local network, to show the user what to type on the other one.</summary>
    public static List<string> LocalAddresses()
    {
        var list = new List<string>();
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (UnicastIPAddressInformation u in nic.GetIPProperties().UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork && IsLocal(u.Address) && !IPAddress.IsLoopback(u.Address))
                        list.Add(u.Address.ToString());
            }
        }
        catch { /* no network information: the list stays empty */ }
        return list.Distinct().ToList();
    }

    /// <summary>
    /// Waits for the other computer, checks it knows the key and password, swaps account lists and
    /// returns the other side's list. Gives up after a few wrong attempts.
    /// </summary>
    public static async Task<List<Entry>> Host(byte[] authKey, Guid vaultId, int port, List<Entry> mine,
        Action<string> log, CancellationToken ct, IPAddress? bind = null)
    {
        // Listen on one local address when it is known, so other network adapters are not even reachable.
        var listener = new TcpListener(bind ?? IPAddress.Any, port);
        try { listener.Start(1); }
        catch (SocketException ex) { throw new SyncException($"Could not listen on port {port}: {ex.Message}"); }
        try
        {
            int failures = 0;
            while (true)
            {
                using TcpClient client = await listener.AcceptTcpClientAsync(ct);
                IPAddress from = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
                if (!IsLocal(from)) { log("Refused a connection from outside the local network."); continue; }
                log($"Connection from {from}. Checking key and password...");
                try
                {
                    return await Exchange(client, authKey, vaultId, mine, isHost: true, ct);
                }
                catch (Exception ex) when (ex is SyncException or IOException or CryptographicException or SocketException or JsonException)
                {
                    if (++failures >= 5) throw new SyncException("Stopped after 5 failed attempts from the network.");
                    log($"That connection was rejected ({failures}/5). Still waiting...");
                }
            }
        }
        finally { listener.Stop(); }
    }

    /// <summary>Connects to the waiting computer and swaps account lists. Returns the other side's list.</summary>
    public static async Task<List<Entry>> Connect(string host, int port, byte[] authKey, Guid vaultId, List<Entry> mine, CancellationToken ct)
    {
        if (!IPAddress.TryParse(host.Trim(), out IPAddress? address))
            throw new SyncException("Type the other computer's address as numbers, for example 192.168.1.20.");
        if (!IsLocal(address)) throw new SyncException("That address is not on the local network. Sync only works inside your own network.");
        using var client = new TcpClient(address.AddressFamily);
        try
        {
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(8));
            await client.ConnectAsync(address, port, connectTimeout.Token);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new SyncException($"Could not reach {address}:{port}. Is the other computer waiting, on the same network, and allowed through its firewall?");
        }
        try { return await Exchange(client, authKey, vaultId, mine, isHost: false, ct); }
        catch (Exception ex) when (ex is IOException or CryptographicException or SocketException) { throw new SyncException(Mismatch); }
    }

    static async Task<List<Entry>> Exchange(TcpClient client, byte[] authKey, Guid vaultId, List<Entry> mine, bool isHost, CancellationToken outer)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(outer);
        timeout.CancelAfter(TimeSpan.FromSeconds(60)); // the whole exchange, so a stalled peer cannot hold the port
        CancellationToken ct = timeout.Token;
        client.NoDelay = true;
        NetworkStream net = client.GetStream();
        net.ReadTimeout = net.WriteTimeout = (int)IoTimeout.TotalMilliseconds;

        // --- handshake: magic, vault id, random nonces, ephemeral public keys (all in the clear, all hashed) ---
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] myPub = ecdh.PublicKey.ExportSubjectPublicKeyInfo();
        byte[] myNonce = RandomNumberGenerator.GetBytes(32);
        using var transcript = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] peerPub;

        byte[] Hello() => Magic.Concat(vaultId.ToByteArray()).Concat(myNonce)
            .Concat(new[] { (byte)(myPub.Length >> 8), (byte)myPub.Length }).Concat(myPub).ToArray();
        async Task<byte[]> ReadHello()
        {
            byte[] head = await ReadExact(net, Magic.Length + 16 + 32 + 2, ct);
            if (!head.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new SyncException("Not a DPM sync connection.");
            // A different vault id means a different vault; the key check below would fail anyway.
            if (!CryptographicOperations.FixedTimeEquals(head.AsSpan(Magic.Length, 16), vaultId.ToByteArray())) throw new SyncException(Mismatch);
            int len = (head[^2] << 8) | head[^1];
            if (len is < 50 or > 200) throw new SyncException("Not a DPM sync connection.");
            byte[] pub = await ReadExact(net, len, ct);
            transcript.AppendData(head);
            transcript.AppendData(pub);
            return pub;
        }

        if (isHost)
        {
            peerPub = await ReadHello();
            byte[] hello = Hello();
            transcript.AppendData(hello);
            await net.WriteAsync(hello, ct);
        }
        else
        {
            byte[] hello = Hello();
            transcript.AppendData(hello);
            await net.WriteAsync(hello, ct);
            peerPub = await ReadHello();
        }

        byte[] shared;
        using (var peer = ECDiffieHellman.Create())
        {
            try
            {
                peer.ImportSubjectPublicKeyInfo(peerPub, out _);
                shared = ecdh.DeriveRawSecretAgreement(peer.PublicKey);
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException) { throw new SyncException("Not a DPM sync connection."); }
        }
        byte[] ikm = authKey.Concat(shared).ToArray();
        byte[] salt = transcript.GetHashAndReset();
        byte[] hostKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, "dpm/sync/host-to-client"u8.ToArray());
        byte[] clientKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, "dpm/sync/client-to-host"u8.ToArray());
        CryptographicOperations.ZeroMemory(ikm);
        CryptographicOperations.ZeroMemory(shared);
        using var send = new Pipe(isHost ? hostKey : clientKey);
        using var recv = new Pipe(isHost ? clientKey : hostKey);
        CryptographicOperations.ZeroMemory(hostKey);
        CryptographicOperations.ZeroMemory(clientKey);

        // --- key confirmation: the client proves itself first, so the host reveals nothing to a stranger ---
        byte[] ok = "dpm-sync-ok"u8.ToArray();
        async Task Prove() => await send.Write(net, ok, ct);
        async Task Check()
        {
            byte[] got;
            try { got = await recv.Read(net, ct, max: 64); } // a stranger cannot make us allocate more than this
            catch (CryptographicException) { throw new SyncException(Mismatch); }
            if (!got.AsSpan().SequenceEqual(ok)) throw new SyncException(Mismatch);
        }
        if (isHost) { await Check(); await Prove(); }
        else { await Prove(); await Check(); }

        // --- the lists ---
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(mine);
        try
        {
            Task sending = send.Write(net, json, ct);
            byte[] theirs = await recv.Read(net, ct);
            await sending;
            try { return Importer.Clean(JsonSerializer.Deserialize<List<Entry>>(theirs), trusted: true); }
            finally { CryptographicOperations.ZeroMemory(theirs); }
        }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    static async Task<byte[]> ReadExact(Stream s, int count, CancellationToken ct)
    {
        byte[] buf = new byte[count];
        await s.ReadExactlyAsync(buf, ct);
        return buf;
    }

    /// <summary>One direction of the encrypted connection: length-prefixed AES-GCM frames with a counter nonce.</summary>
    sealed class Pipe : IDisposable
    {
        readonly AesGcm _aes;
        ulong _counter;

        public Pipe(byte[] key) => _aes = new AesGcm(key, 16);

        byte[] NextNonce()
        {
            byte[] nonce = new byte[12];
            BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), _counter++);
            return nonce;
        }

        public async Task Write(Stream s, byte[] plain, CancellationToken ct)
        {
            byte[] frame = new byte[4 + plain.Length + 16];
            BinaryPrimitives.WriteInt32BigEndian(frame, plain.Length + 16);
            _aes.Encrypt(NextNonce(), plain, frame.AsSpan(4, plain.Length), frame.AsSpan(4 + plain.Length, 16), frame.AsSpan(0, 4));
            await s.WriteAsync(frame, ct);
            await s.FlushAsync(ct);
        }

        public async Task<byte[]> Read(Stream s, CancellationToken ct, int max = MaxFrame)
        {
            byte[] head = await ReadExact(s, 4, ct);
            int len = BinaryPrimitives.ReadInt32BigEndian(head);
            if (len < 16 || len > max) throw new SyncException(Mismatch);
            byte[] body = await ReadExact(s, len, ct);
            byte[] plain = new byte[len - 16];
            _aes.Decrypt(NextNonce(), body.AsSpan(0, len - 16), body.AsSpan(len - 16, 16), plain, head);
            return plain;
        }

        public void Dispose() => _aes.Dispose();
    }

    // ---------- merge ----------

    /// <summary>The moment an account last changed in any way (edit, trash/restore, verified mark).</summary>
    static DateTime Stamp(Entry e) => new[] { e.Updated, e.Deleted ?? DateTime.MinValue, e.Verified ?? DateTime.MinValue }.Max();

    static string Fingerprint(Entry e) =>
        string.Join("\u0001", e.Site.Trim().ToLowerInvariant(), e.Url.Trim().ToLowerInvariant(), e.Username.Trim().ToLowerInvariant(), e.Password);

    /// <summary>
    /// Folds the other computer's accounts into the local list. The same account (same id) keeps whichever
    /// copy changed last, with both password histories joined. Accounts only the other side has are added,
    /// unless an identical one (same site, address, login and password) is already here. Nothing is removed:
    /// a deletion travels as "in the trash". Run on both sides, both end with the same accounts.
    /// </summary>
    public static MergeResult Merge(List<Entry> local, List<Entry> remote)
    {
        int added = 0, updated = 0, unchanged = 0;
        var byId = local.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
        var known = new HashSet<string>(local.Select(Fingerprint));
        foreach (Entry r in remote)
        {
            if (string.IsNullOrWhiteSpace(r.Id)) continue; // not something this app wrote
            r.Revealed = false;
            if (byId.TryGetValue(r.Id, out Entry? mine))
            {
                var history = mine.History.Concat(r.History)
                    .GroupBy(h => (h.Password, h.Until)).Select(g => g.First())
                    .OrderByDescending(h => h.Until).Take(10).ToList();
                int cmp = Stamp(r).CompareTo(Stamp(mine));
                // Equal times but different content: pick the same winner on both sides.
                if (cmp == 0) cmp = string.CompareOrdinal(JsonSerializer.Serialize(r), JsonSerializer.Serialize(mine));
                bool historyGrew = history.Count != mine.History.Count;
                if (cmp > 0)
                {
                    r.History = history;
                    local[local.IndexOf(mine)] = r;
                    byId[r.Id] = r;
                    updated++;
                }
                else
                {
                    mine.History = history;
                    if (historyGrew) updated++; else unchanged++;
                }
            }
            else if (known.Contains(Fingerprint(r))) unchanged++;
            else
            {
                local.Add(r);
                byId[r.Id] = r;
                known.Add(Fingerprint(r));
                added++;
            }
        }
        return new MergeResult(added, updated, unchanged);
    }
}

using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace Dpm;

public class BreachException : Exception
{
    public BreachException(string message) : base(message) { }
}

/// <summary>
/// Checks passwords against the public list of leaked passwords at Have I Been Pwned, without
/// revealing them. This is the ONLY part of DPM that talks to the internet, and only when the user
/// presses the button for it.
///
/// What leaves this computer, per password: the first 5 of the 40 characters of its SHA-1 fingerprint.
/// The service answers with every leaked fingerprint that starts with those 5 characters (hundreds),
/// and the comparison with the full fingerprint happens here. The password, its full fingerprint,
/// the site and the login are never sent. Roughly a million different passwords share each 5-character
/// start, so the request does not identify the password.
/// </summary>
public static class Breach
{
    const string Service = "https://api.pwnedpasswords.com/range/";

    /// <summary>The 5 characters that are sent, and the 35 that stay here.</summary>
    public static (string Prefix, string Suffix) Split(string password)
    {
        string hex = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
        return (hex[..5], hex[5..]);
    }

    /// <summary>How often the fingerprint ending in <paramref name="suffix"/> appears in one answer of the service.</summary>
    public static int CountIn(string answer, string suffix)
    {
        foreach (string line in answer.Split('\n'))
        {
            int colon = line.IndexOf(':');
            if (colon != 35 || !line.AsSpan(0, 35).Equals(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            return int.TryParse(line.AsSpan(colon + 1).Trim(), out int n) ? n : 0; // padding lines carry 0
        }
        return 0;
    }

    /// <summary>
    /// Returns, for each leaked password among those given, how many times it appears in known leaks.
    /// Passwords that were not found are not in the result.
    /// </summary>
    public static async Task<Dictionary<string, int>> Check(IEnumerable<string> passwords, Action<int, int>? progress, CancellationToken ct)
    {
        var byPrefix = passwords.Where(p => p.Length > 0).Distinct()
            .Select(p => (Password: p, Hash: Split(p)))
            .GroupBy(x => x.Hash.Prefix).ToList();
        var result = new Dictionary<string, int>();
        if (byPrefix.Count == 0) return result;

        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = true })
        { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DPM-breach-check");
        http.DefaultRequestHeaders.Add("Add-Padding", "true"); // answers get random extra lines, hiding their size

        int done = 0;
        foreach (var group in byPrefix)
        {
            ct.ThrowIfCancellationRequested();
            string answer;
            try
            {
                using HttpResponseMessage r = await http.GetAsync(Service + group.Key, ct);
                if (!r.IsSuccessStatusCode) throw new BreachException($"The breach list service answered with an error ({(int)r.StatusCode}). Nothing was checked after that point; try again later.");
                answer = await r.Content.ReadAsStringAsync(ct);
            }
            catch (HttpRequestException) { throw new BreachException("Could not reach the breach list. Is this computer connected to the internet?"); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new BreachException("The breach list did not answer in time. Try again later."); }
            foreach (var x in group)
            {
                int n = CountIn(answer, x.Hash.Suffix);
                if (n > 0) result[x.Password] = n;
            }
            progress?.Invoke(++done, byPrefix.Count);
        }
        return result;
    }
}

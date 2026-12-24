using System.Runtime.InteropServices;
using Windows.Security.Credentials;
using Windows.Security.Cryptography;

namespace Dpm;

/// <summary>
/// Windows Hello. Each vault has its own Hello key pair that never leaves this PC.
/// Signing the challenge from the key file needs a Hello sign-in (PIN, fingerprint or face),
/// and the signature is what decrypts the key file.
/// </summary>
public static class Hello
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string cls, string? name);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hwnd);

    // The Hello prompt often opens behind the app; pull it to the front.
    static async Task BringPromptForward(CancellationToken ct)
    {
        try
        {
            for (int i = 0; i < 60 && !ct.IsCancellationRequested; i++)
            {
                await Task.Delay(150, ct);
                IntPtr h = FindWindow("Credential Dialog Xaml Host", null);
                if (h != IntPtr.Zero) { SetForegroundWindow(h); return; }
            }
        }
        catch (OperationCanceledException) { }
    }

    public static async Task<bool> IsSupported()
    {
        try { return await KeyCredentialManager.IsSupportedAsync(); }
        catch { return false; }
    }

    static string Describe(KeyCredentialStatus s) => s switch
    {
        KeyCredentialStatus.UserCanceled => "Windows Hello sign-in was cancelled.",
        KeyCredentialStatus.NotFound =>
            "This PC has no Windows Hello key for this vault (wrong PC, or Windows Hello was reset).",
        KeyCredentialStatus.UserPrefersPassword => "Windows Hello sign-in is required (password is not accepted).",
        KeyCredentialStatus.SecurityDeviceLocked => "The security device is locked. Try again later.",
        _ => "Windows Hello failed: " + s,
    };

    public static async Task<string?> Create(string name)
    {
        using var cts = new CancellationTokenSource();
        _ = BringPromptForward(cts.Token);
        try
        {
            var r = await KeyCredentialManager.RequestCreateAsync(name, KeyCredentialCreationOption.ReplaceExisting);
            return r.Status == KeyCredentialStatus.Success ? null : Describe(r.Status);
        }
        catch (Exception ex) { return "Windows Hello failed: " + ex.Message; }
        finally { cts.Cancel(); }
    }

    /// <summary>Removes a Windows Hello key that no key file uses any more. Failing to is harmless.</summary>
    public static async Task Delete(string name)
    {
        try { await KeyCredentialManager.DeleteAsync(name); }
        catch { /* already gone, or Hello unavailable */ }
    }

    public static async Task<(byte[]? Signature, string? Error)> Sign(string name, byte[] challenge)
    {
        using var cts = new CancellationTokenSource();
        try
        {
            var open = await KeyCredentialManager.OpenAsync(name);
            if (open.Status != KeyCredentialStatus.Success) return (null, Describe(open.Status));
            _ = BringPromptForward(cts.Token);
            var r = await open.Credential.RequestSignAsync(CryptographicBuffer.CreateFromByteArray(challenge));
            if (r.Status != KeyCredentialStatus.Success) return (null, Describe(r.Status));
            CryptographicBuffer.CopyToByteArray(r.Result, out byte[] sig);
            return (sig, null);
        }
        catch (Exception ex) { return (null, "Windows Hello failed: " + ex.Message); }
        finally { cts.Cancel(); }
    }
}

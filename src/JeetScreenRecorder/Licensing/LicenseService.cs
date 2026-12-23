using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JeetScreenRecorder.Utils;
using Microsoft.Win32;

namespace JeetScreenRecorder.Licensing;

public sealed record LicenseStatus(
    bool Allowed,
    string Status,
    string BadgeText,
    string DetailText,
    string? ExpiresOn,
    bool HasActivationToken);

public sealed class LicenseService
{
    public const string LicenseServerUrl = "https://adm.jsrecorder.com";
    public const string BuyUrl = "https://jsrecorder.com";

    private const string PublicKeyBase64 =
        "MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAlOnIzKwq7DrUheFNeqSv" +
        "S92jJx8hgOGGcnzbmo+Ec9QVtwOGUSCfRErbhjxCQUeXoCGX3vzCUA/TOecARS//" +
        "983r57ZIW0x7u1jXapmEtDjsRtTxvWRzmKBwpe/AG8FoZ0+lZps3IO1TtxJbkKVm" +
        "5Rr2PtE8t9An/ZqR+CBS562bLC9VADDt/av+3B4nOkw54z+/74KUkHv1HD6ciHZe" +
        "m96FlSR0qCllD8Mg6Fx6ImSFvn0lvJKPAUGpZ/lN8wGsr1ia1uaFZLoMzMeNs1wU" +
        "sLTED0TdJ7vhDx4ii/Bjg37ReXl8a0SW7MIZtg+fsyQTcoPlS+DAyE2FVLWjUTzC" +
        "vwIDAQAB";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly string _statePath;
    private LocalState _state;

    public LicenseStatus Current { get; private set; } =
        new(true, "checking", "Checking...", "Checking license...", null, false);

    public event EventHandler? StatusChanged;

    private sealed class LocalState
    {
        public string InstallationId { get; set; } = Guid.NewGuid().ToString();
        public string? ProtectedTokenBase64 { get; set; }
        public long LastServerTime { get; set; }
        public string? LastStatus { get; set; }
        public string? LastExpiresOn { get; set; }
        public long OfflineValidUntil { get; set; }
        public int? LastDaysRemaining { get; set; }
    }

    public LicenseService()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JSRecorder");
        Directory.CreateDirectory(dir);
        _statePath = Path.Combine(dir, "license.json");
        _state = LoadState();
    }

    private LocalState LoadState()
    {
        try
        {
            if (File.Exists(_statePath))
                return JsonSerializer.Deserialize<LocalState>(File.ReadAllText(_statePath)) ?? new LocalState();
        }
        catch { }
        var st = new LocalState();
        SaveState(st);
        return st;
    }

    private void SaveState(LocalState st)
    {
        try { File.WriteAllText(_statePath, JsonSerializer.Serialize(st)); } catch { }
    }

    private static string GetDeviceId()
    {
        string guid = "";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            guid = key?.GetValue("MachineGuid")?.ToString() ?? "";
        }
        catch { }
        var raw = $"{guid}|{Environment.MachineName}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }

    private static string MakeNonce() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static byte[] MachineKey()
    {
        var raw = $"{GetDeviceId()}|{Environment.UserName}|JSRecorder-Token-Key";
        return SHA256.HashData(Encoding.UTF8.GetBytes(raw));
    }

    private static string? Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain)) return null;
        using var aes = Aes.Create();
        aes.Key = MachineKey();
        aes.GenerateIV();
        using var enc = aes.CreateEncryptor();
        var pt = Encoding.UTF8.GetBytes(plain);
        var ct = enc.TransformFinalBlock(pt, 0, pt.Length);
        var outBytes = new byte[aes.IV.Length + ct.Length];
        Buffer.BlockCopy(aes.IV, 0, outBytes, 0, aes.IV.Length);
        Buffer.BlockCopy(ct, 0, outBytes, aes.IV.Length, ct.Length);
        return Convert.ToBase64String(outBytes);
    }

    private static string? Unprotect(string? b64)
    {
        if (string.IsNullOrEmpty(b64)) return null;
        try
        {
            var all = Convert.FromBase64String(b64);
            if (all.Length <= 16) return null;
            using var aes = Aes.Create();
            aes.Key = MachineKey();
            var iv = new byte[16];
            Buffer.BlockCopy(all, 0, iv, 0, 16);
            aes.IV = iv;
            using var dec = aes.CreateDecryptor();
            var pt = dec.TransformFinalBlock(all, 16, all.Length - 16);
            return Encoding.UTF8.GetString(pt);
        }
        catch { return null; }
    }

    private static long ReadUnixTime(JsonElement p, string prop)
    {
        if (!p.TryGetProperty(prop, out var el)) return 0;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v)) return v;
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString();
            if (long.TryParse(s, out var lv)) return lv;
            if (DateTimeOffset.TryParse(s, out var dto)) return dto.ToUnixTimeSeconds();
        }
        return 0;
    }

    private static int? ReadInt(JsonElement p, string prop)
    {
        if (!p.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v)) return v;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var dv)) return (int)Math.Round(dv);
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var sv)) return sv;
        return null;
    }

    private bool VerifySigned(JsonElement root, string sentNonce, string expectedDeviceId, out JsonDocument? signedDoc, out string err)
    {
        signedDoc = null;
        err = "";
        if (!root.TryGetProperty("signed", out var sEl) || !root.TryGetProperty("signature", out var sigEl))
        {
            err = "Missing signed payload";
            return false;
        }
        var signedStr = sEl.GetString() ?? "";
        var sigStr = sigEl.GetString() ?? "";
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKeyBase64), out _);
        if (!rsa.VerifyData(Encoding.UTF8.GetBytes(signedStr), Convert.FromBase64String(sigStr), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
        {
            err = "Invalid RSA signature";
            return false;
        }

        signedDoc = JsonDocument.Parse(signedStr);
        var p = signedDoc.RootElement;
        if ((p.TryGetProperty("nonce", out var nEl) ? nEl.GetString() : null) != sentNonce)
        {
            err = "Nonce mismatch";
            return false;
        }
        if ((p.TryGetProperty("device_id", out var dEl) ? dEl.GetString() : null) != expectedDeviceId)
        {
            err = "Device mismatch";
            return false;
        }
        long srvTime = ReadUnixTime(p, "server_time");
        if (_state.LastServerTime > 0 && srvTime > 0 && srvTime + 60 < _state.LastServerTime)
        {
            err = "Clock rollback detected";
            return false;
        }
        if (srvTime > _state.LastServerTime) _state.LastServerTime = srvTime;
        return true;
    }

    private static async Task<(int Code, JsonDocument? Doc)> PostAsync(string path, object body)
    {
        var json = JsonSerializer.Serialize(body);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync(LicenseServerUrl + path, content);
        var txt = await resp.Content.ReadAsStringAsync();
        JsonDocument? doc = null;
        try { doc = JsonDocument.Parse(txt); } catch { }
        return ((int)resp.StatusCode, doc);
    }

    public async Task<LicenseStatus> RefreshAsync()
    {
        var devId = GetDeviceId();
        var nonce = MakeNonce();
        var token = Unprotect(_state.ProtectedTokenBase64);
        var ver = AppInfo.Version;

        try
        {
            if (!string.IsNullOrEmpty(token))
            {
                var (code, doc) = await PostAsync("/api/license/heartbeat", new
                {
                    activation_token = token,
                    device_id = devId,
                    app_version = ver,
                    nonce
                });
                if (doc != null && doc.RootElement.TryGetProperty("signed", out _))
                {
                    if (!VerifySigned(doc.RootElement, nonce, devId, out var sDoc, out var err))
                        return SetStatus(new LicenseStatus(false, "tampered", "🔒 Invalid", err, null, false));

                    var p = sDoc!.RootElement;
                    var status = p.GetProperty("status").GetString() ?? "expired";
                    var expOn = p.TryGetProperty("expires_on", out var eEl) ? eEl.GetString() : null;
                    long off = ReadUnixTime(p, "offline_valid_until");
                    _state.LastStatus = status;
                    _state.LastExpiresOn = expOn;
                    _state.OfflineValidUntil = off;
                    if (status is "not_activated" or "deactivated") _state.ProtectedTokenBase64 = null;
                    SaveState(_state);

                    bool ok = status == "active";
                    return SetStatus(new LicenseStatus(
                        ok, status,
                        ok ? $"✓ Licensed{(expOn != null ? $" • Expires {expOn}" : "")}" : "🔒 License Expired",
                        ok ? $"Active license{(expOn != null ? $" (expires {expOn})" : "")}." : "Your license is not active.",
                        expOn, ok));
                }
                if (code == 403)
                {
                    _state.ProtectedTokenBase64 = null;
                    _state.LastStatus = "expired";
                    SaveState(_state);
                }
            }

            var (_, tDoc) = await PostAsync("/api/trial/register", new
            {
                installation_id = _state.InstallationId,
                device_id = devId,
                app_version = ver,
                nonce
            });
            if (tDoc != null && tDoc.RootElement.TryGetProperty("signed", out _))
            {
                if (!VerifySigned(tDoc.RootElement, nonce, devId, out var sDoc, out var err))
                    return SetStatus(new LicenseStatus(false, "tampered", "🔒 Invalid", err, null, false));

                var p = sDoc!.RootElement;
                var status = p.GetProperty("status").GetString() ?? "trial_expired";
                int? days = ReadInt(p, "days_remaining");
                long off = ReadUnixTime(p, "offline_valid_until");
                _state.LastStatus = status;
                _state.LastDaysRemaining = days;
                _state.OfflineValidUntil = off;
                SaveState(_state);

                bool ok = status == "trial_active";
                return SetStatus(new LicenseStatus(
                    ok, status,
                    ok ? $"⏳ Trial ({days ?? 0}d left)" : "🔒 Trial Expired",
                    ok ? $"Free trial active ({days ?? 0} days remaining)." : "Free trial has expired. Please enter a license key.",
                    null, false));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"License check offline fallback: {ex.Message}");
        }

        // Offline grace fallback
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool grace = (_state.LastStatus is "active" or "trial_active") && _state.OfflineValidUntil > now;
        if (grace)
        {
            bool isPaid = _state.LastStatus == "active";
            return SetStatus(new LicenseStatus(
                true, _state.LastStatus!,
                isPaid ? $"✓ Licensed (Offline)" : $"⏳ Trial (Offline)",
                "Offline grace window active.",
                _state.LastExpiresOn, isPaid));
        }

        return SetStatus(new LicenseStatus(false, "unverified", "🔒 License Required", "Could not verify license online.", null, false));
    }

    public async Task<LicenseStatus> ActivateAsync(string licenseKey)
    {
        var devId = GetDeviceId();
        var nonce = MakeNonce();
        var (code, doc) = await PostAsync("/api/license/activate", new
        {
            license_key = licenseKey.Trim(),
            installation_id = _state.InstallationId,
            device_id = devId,
            device_name = Environment.MachineName,
            app_version = AppInfo.Version,
            nonce
        });

        if (doc != null && doc.RootElement.TryGetProperty("signed", out _))
        {
            if (!VerifySigned(doc.RootElement, nonce, devId, out var sDoc, out var err))
                throw new InvalidOperationException(err);

            var p = sDoc!.RootElement;
            var token = p.TryGetProperty("activation_token", out var tokEl) ? tokEl.GetString() : null;
            var expOn = p.TryGetProperty("expires_on", out var eEl) ? eEl.GetString() : null;
            long off = ReadUnixTime(p, "offline_valid_until");

            _state.ProtectedTokenBase64 = Protect(token);
            _state.LastStatus = "active";
            _state.LastExpiresOn = expOn;
            _state.OfflineValidUntil = off;
            SaveState(_state);
            return await RefreshAsync();
        }

        var msg = doc?.RootElement.TryGetProperty("message", out var mEl) == true ? mEl.GetString() : $"Activation failed (HTTP {code})";
        throw new InvalidOperationException(msg);
    }

    public async Task<LicenseStatus> DeactivateAsync()
    {
        var token = Unprotect(_state.ProtectedTokenBase64);
        if (!string.IsNullOrEmpty(token))
        {
            try
            {
                await PostAsync("/api/license/deactivate", new
                {
                    activation_token = token,
                    device_id = GetDeviceId(),
                    app_version = AppInfo.Version,
                    nonce = MakeNonce()
                });
            }
            catch { }
        }
        _state.ProtectedTokenBase64 = null;
        _state.LastStatus = null;
        _state.OfflineValidUntil = 0;
        SaveState(_state);
        return await RefreshAsync();
    }

    private LicenseStatus SetStatus(LicenseStatus st)
    {
        Current = st;
        StatusChanged?.Invoke(this, EventArgs.Empty);
        return st;
    }
}

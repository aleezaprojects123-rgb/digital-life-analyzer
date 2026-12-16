using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dla.Agent.Switch;

/// <summary>What the local link hands a receipt to.</summary>
public interface IReceiptSink
{
    /// <summary>Takes a signed state from the server. False if it is not one, is older, or is for another account.</summary>
    bool Apply(string payload, string signature);
}

/// <summary>
/// The one Start/Stop switch for website recording and screen capture, as the server last signed it after an emailed code.
/// The extension only carries the "receipt" here; this class checks the signature, so another program can not stop or
/// start tracking by saying so.
///
///   payload   "dla-switch-v1|account id|on or off|changed, in milliseconds"
///   signature ECDSA P-256 with SHA-256 over the payload, r || s, base64
///
/// The first account seen is the only one listened to. To change it, delete <see cref="FileName"/> while the agent is not
/// running. The newest receipt is saved there and checked again at the next start:
///   no file          tracking is on (after consent), as before any code was ever used,
///   a good file      what it says,
///   a damaged file   tracking is OFF until a good receipt arrives.
///
/// KNOWN LIMITS. Deleting the file turns tracking on again. Whoever can replace this program can replace the public key.
/// </summary>
public sealed class TrackingSwitch : IReceiptSink
{
    public const string FileName = "tracking-switch.json";

    /// <summary>The public half of the server's TRACKING_SIGNING_KEY. A server with another key needs its public key here.</summary>
    public const string ServerPublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEbz1kopr1XKHoBKl25wL23gbY+Y4KJJPYn6MwzcPfAUmk6j53JqGzovzhUKyrwXfzvyJJ1f/xOFNFasM/f69jtQ==";

    private const string Prefix = "dla-switch-v1";

    private readonly string _path;
    private readonly AgentState _state;
    private readonly IAgentLog? _log;
    private readonly byte[] _publicKey;
    private readonly object _gate = new();
    private Receipt? _current;

    private sealed record Receipt(string Account, bool On, long ChangedMs);

    public TrackingSwitch(string dataDir, AgentState state, IAgentLog? log = null, string publicKey = ServerPublicKey)
    {
        _path = Path.Combine(dataDir, FileName);
        _state = state;
        _log = log;
        _publicKey = Convert.FromBase64String(publicKey);
    }

    /// <summary>Applies what was saved. Call once, before anything can be captured.</summary>
    public void Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(_path));
                var root = doc.RootElement;
                _current = Verify(root.GetProperty("payload").GetString()!, root.GetProperty("signature").GetString()!);
            }
            catch (Exception ex)
            {
                _log?.Write($"The saved tracking switch could not be read ({ex.GetType().Name}).");
            }
            if (_current is null)
                _log?.Write("The saved tracking switch is not valid: tracking stays off until a code switches it on.");
            _state.SetTrackingEnabled(_current?.On ?? false);
        }
    }

    public bool Apply(string payload, string signature)
    {
        lock (_gate)
        {
            var next = Verify(payload, signature);
            if (next is null) return false;
            if (_current is { } now)
            {
                if (next.Account != now.Account) return false;
                if (next.ChangedMs <= now.ChangedMs) return next == now;
            }
            _current = next;
            Save(payload, signature);
            _state.SetTrackingEnabled(next.On);
            return true;
        }
    }

    private Receipt? Verify(string payload, string signature)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(_publicKey, out _);
            if (!key.VerifyData(Encoding.UTF8.GetBytes(payload), Convert.FromBase64String(signature), HashAlgorithmName.SHA256)) return null;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
        var parts = payload.Split('|');
        if (parts.Length != 4 || parts[0] != Prefix || parts[1].Length == 0 || parts[2] is not ("on" or "off")) return null;
        return long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var ms) ? new Receipt(parts[1], parts[2] == "on", ms) : null;
    }

    private void Save(string payload, string signature)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new { payload, signature }));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            // It still applies now; after a restart the extension sends it again.
            _log?.Write($"The tracking switch could not be saved ({ex.GetType().Name}).");
        }
    }
}

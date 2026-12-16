using System.Security.Cryptography;
using System.Text;
using Dla.Agent.Link;
using Dla.Agent.Switch;

namespace Dla.Agent.Tests;

/// <summary>Signs receipts the way the server does, with a key made for the test and thrown away with it.</summary>
internal sealed class TestSigner : IDisposable
{
    public const string Account = "11111111-2222-4333-8444-555555555555";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public string PublicKey => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());

    public (string Payload, string Signature) Sign(bool on, long changedMs, string account = Account) =>
        SignText($"dla-switch-v1|{account}|{(on ? "on" : "off")}|{changedMs}");

    public (string Payload, string Signature) SignText(string payload) =>
        (payload, Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(payload), HashAlgorithmName.SHA256)));

    public void Dispose() => _key.Dispose();
}

/// <summary>The emailed-code switch as the agent sees it: only a receipt signed by the server changes it.</summary>
public sealed class TrackingSwitchTests : IDisposable
{
    private readonly TempData _temp = new();
    private readonly TestSigner _server = new();

    public void Dispose()
    {
        _server.Dispose();
        _temp.Dispose();
    }

    private string SavedFile => Path.Combine(_temp.DataDir, TrackingSwitch.FileName);

    /// <summary>One start of the agent.</summary>
    private (TrackingSwitch Switch, AgentState State) Start()
    {
        var state = new AgentState();
        var sw = new TrackingSwitch(_temp.DataDir, state, new FakeLog(), _server.PublicKey);
        sw.Load();
        return (sw, state);
    }

    private static bool Apply(TrackingSwitch sw, (string Payload, string Signature) receipt) => sw.Apply(receipt.Payload, receipt.Signature);

    [Fact]
    public void With_nothing_received_tracking_is_on_and_nothing_is_written()
    {
        var (_, state) = Start();
        Assert.True(state.TrackingEnabled);
        Assert.False(File.Exists(SavedFile));
    }

    [Fact]
    public void A_signed_stop_stops_and_a_signed_start_starts_again()
    {
        var (sw, state) = Start();
        Assert.True(Apply(sw, _server.Sign(on: false, 1000)));
        Assert.False(state.TrackingEnabled);
        Assert.True(Apply(sw, _server.Sign(on: true, 2000)));
        Assert.True(state.TrackingEnabled);
    }

    [Fact]
    public void A_stop_survives_a_restart()
    {
        Apply(Start().Switch, _server.Sign(on: false, 1000));
        var (_, state) = Start();
        Assert.False(state.TrackingEnabled);
    }

    [Fact]
    public void Nothing_that_the_server_did_not_sign_changes_it()
    {
        var (sw, state) = Start();
        using var other = new TestSigner();
        var real = _server.Sign(on: false, 1000);

        Assert.False(Apply(sw, other.Sign(on: false, 1000)));                                  // another key
        Assert.False(sw.Apply(real.Payload.Replace("|off|", "|on|"), real.Signature));         // changed after signing
        Assert.False(sw.Apply(real.Payload, "not base64"));
        Assert.False(Apply(sw, _server.SignText("dla-switch-v1|a|maybe|1000")));               // signed, but not a switch
        Assert.False(Apply(sw, _server.SignText("something-else|a|off|1000")));

        Assert.True(state.TrackingEnabled);
        Assert.False(File.Exists(SavedFile));
    }

    [Fact]
    public void An_older_receipt_can_not_be_replayed()
    {
        var (sw, state) = Start();
        var stop = _server.Sign(on: false, 1000);
        Apply(sw, stop);
        Apply(sw, _server.Sign(on: true, 2000));
        Assert.False(Apply(sw, stop));
        Assert.True(state.TrackingEnabled);
        Assert.False(Apply(Start().Switch, stop));     // nor after a restart
    }

    [Fact]
    public void The_same_receipt_again_is_fine_and_changes_nothing()
    {
        var (sw, state) = Start();
        var stop = _server.Sign(on: false, 1000);
        Assert.True(Apply(sw, stop));
        var changes = 0;
        state.Changed += (_, _) => changes++;
        Assert.True(Apply(sw, stop));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Only_the_first_account_is_listened_to_until_the_file_is_deleted()
    {
        var (sw, state) = Start();
        Apply(sw, _server.Sign(on: true, 1000));
        var other = _server.Sign(on: false, 5000, account: "99999999-2222-4333-8444-555555555555");

        Assert.False(Apply(sw, other));
        Assert.True(state.TrackingEnabled);
        Assert.False(Apply(Start().Switch, other));

        File.Delete(SavedFile);
        var again = Start();
        Assert.True(Apply(again.Switch, other));
        Assert.False(again.State.TrackingEnabled);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"payload":"dla-switch-v1|a|on|1","signature":"AAAA"}""")]
    [InlineData("""{"state":"on"}""")]
    public void A_damaged_file_means_stopped_until_a_signed_receipt_arrives(string content)
    {
        _temp.WriteFile(TrackingSwitch.FileName, content);
        var (sw, state) = Start();
        Assert.False(state.TrackingEnabled);
        Assert.True(Apply(sw, _server.Sign(on: true, 1000)));
        Assert.True(state.TrackingEnabled);
    }

    [Fact]
    public void A_receipt_made_by_the_server_code_is_accepted()
    {
        // Made once with cloud/backend/app/receipts.py and a throwaway key that was not kept: the two sides agree on the format.
        const string publicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAExa1L5HrIeD88B54XEcFLlTQWw3MumoDWxjktqWwwR7x1wq51kWiEtN6ZobQ67PyaIbaSJefL5iJOB35jnw2J3Q==";
        const string payload = "dla-switch-v1|11111111-2222-4333-8444-555555555555|off|1797411600000";
        const string signature = "Y7Xd5C+ZxLGKK+/7UdeN2MaUq9MtQuqvW1XZXxRyUPifzGwVAh8RDQ7Vx91TP3bjpnkDGTds9P1faX68YnQ/ew==";
        var state = new AgentState();
        var sw = new TrackingSwitch(_temp.DataDir, state, publicKey: publicKey);

        Assert.True(sw.Apply(payload, signature));
        Assert.False(state.TrackingEnabled);
    }

    [Fact]
    public void The_built_in_public_key_is_a_usable_P256_key()
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(TrackingSwitch.ServerPublicKey), out _);
        Assert.Equal(256, key.KeySize);
    }

    // ---- through the heartbeat route ---------------------------------------------------------------------------------

    private static StatusAnswer Beat(TrackingSwitch sw, (string Payload, string Signature) receipt, int consentVersion = 5)
    {
        const int port = 49721;
        var raw = LinkTestData.Request(port, "POST", "/extension-state");
        var body = System.Text.Json.JsonSerializer.Serialize(new { browser = "chrome", receipt = new { payload = receipt.Payload, signature = receipt.Signature } });
        return LocalStatusLink.Evaluate(
            raw[..raw.IndexOf("\r\n\r\n", StringComparison.Ordinal)],
            LinkTestData.Config(port, LinkTestData.ChromeId),
            new FixedStatus(new AgentStatus(consentVersion != 0, consentVersion != 0, consentVersion)),
            body,
            receipts: sw);
    }

    [Fact]
    public void A_heartbeat_carries_the_receipt_to_the_switch_but_never_without_consent()
    {
        var (sw, state) = Start();
        Assert.Equal(403, Beat(sw, _server.Sign(on: false, 1000), consentVersion: 0).Status);
        Assert.True(state.TrackingEnabled);
        Assert.Equal(200, Beat(sw, _server.Sign(on: false, 1000)).Status);
        Assert.False(state.TrackingEnabled);
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;
using Dla.Agent.Link;
using Dla.Agent.Reports;
using Xunit.Abstractions;
using static Dla.Agent.Tests.ReportTests;

namespace Dla.Agent.Tests;

/// <summary>What came back on a raw socket: all the bytes until the link closed the connection (empty when it hung up without answering).</summary>
internal sealed class Reply(byte[] bytes)
{
    public byte[] Bytes { get; } = bytes;
    public bool NoAnswer => Bytes.Length == 0;
    private int Split => Bytes.AsSpan().IndexOf("\r\n\r\n"u8);
    public string Head => Split < 0 ? Encoding.Latin1.GetString(Bytes) : Encoding.Latin1.GetString(Bytes, 0, Split);
    public byte[] Body => Split < 0 ? [] : Bytes[(Split + 4)..];
    public string StatusLine => Head.Split("\r\n")[0];
    public string[] HeaderLines => Head.Split("\r\n").Skip(1).ToArray();
    public string Text => Encoding.Latin1.GetString(Bytes);
}

internal sealed class CountingSink : IEventSink
{
    public int Appended;
    public bool AppendEvent(string jsonLine) { Interlocked.Increment(ref Appended); return true; }
    public bool AppendEvents(IReadOnlyList<string> jsonLines) { Interlocked.Add(ref Appended, jsonLines.Count); return true; }
}

internal sealed class RigReports : IReportService
{
    private static ActivityReport One(ReportKind kind) => ReportGenerator.Build(
        kind == ReportKind.Weekly ? ReportPeriod.Week(new DateOnly(2026, 10, 26), TimeZoneInfo.Utc) : ReportPeriod.Month(2026, 10, TimeZoneInfo.Utc),
        [Ev("a", T(2026, 10, 27, 9), 600)], new DateOnly(2026, 10, 29));
    public ActivityReport GetCurrentWeeklyReport() => One(ReportKind.Weekly);
    public ActivityReport GetPreviousWeeklyReport() => One(ReportKind.Weekly);
    public ActivityReport GetCurrentMonthlyReport() => One(ReportKind.Monthly);
    public ActivityReport GetPreviousMonthlyReport() => One(ReportKind.Monthly);
    public DashboardToday GetTodayDashboard() => DashboardToday.From(ReportGenerator.Build(ReportPeriod.Day(new DateOnly(2026, 10, 27), TimeZoneInfo.Utc), [Ev("a", T(2026, 10, 27, 9), 600)], new DateOnly(2026, 10, 27)));
}

/// <summary>
/// A real link on a real loopback port, with a throwaway ui folder (made-up files only) and a real UiAccess token.
/// withFiles false builds the link exactly as it was before the dashboard existed (no StaticFiles).
/// </summary>
internal sealed class StaticLinkRig : IDisposable
{
    public readonly TempData Data = new();
    public readonly UiFolder Ui = new();
    public readonly UiAccess Access;
    public readonly int Port = LinkTestData.FreePort();
    public readonly CountingSink Sink = new();
    public readonly LocalStatusLink Link;
    public readonly FixedStatus Status;

    public string OwnOrigin => $"http://127.0.0.1:{Port}";

    public StaticLinkRig(bool withFiles = true, bool agreed = true)
    {
        Access = UiAccess.Create(Data.DataDir)!;
        Ui.Token = Access.Token;
        Status = new FixedStatus(new AgentStatus(agreed, agreed, 2));
        Link = new LocalStatusLink(LinkTestData.Config(Port, LinkTestData.ChromeId), Status, sink: Sink, reports: new RigReports(), ui: Access, files: withFiles ? Ui.Files : null);
        Assert.True(Link.Start());
    }

    /// <summary>The page exactly as the link must send it: the file with the meta tag after the head tag.</summary>
    public byte[] ExpectedPage() => Encoding.UTF8.GetBytes(UiFolder.DefaultIndex.Replace("<head>", $"<head><meta name=\"dla-ui-token\" content=\"{Access.Token}\">"));

    /// <summary>A GET with the right Host and, by default, no Origin (what a browser sends for a same-origin GET).</summary>
    public string Get(string target, string? origin = null, string extra = "", string? host = "HOST") =>
        LinkTestData.Request(Port, "GET", target, origin: origin, host: host, extra: extra);

    public Task<Reply> Fetch(string request, int timeoutMs = 8000) => StaticLinkRig.FetchFrom(Port, request, timeoutMs);

    public static async Task<Reply> FetchFrom(int port, string request, int timeoutMs = 8000)
    {
        var received = new MemoryStream();
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.Latin1.GetBytes(request), cts.Token);
            var buffer = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(buffer, cts.Token)) > 0) received.Write(buffer, 0, read);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException) { }
        return new Reply(received.ToArray());
    }

    public void Dispose()
    {
        Link.Dispose();
        Ui.Dispose();
        Data.Dispose();
    }
}

public class StaticLinkLiveTests(ITestOutputHelper output) : IDisposable
{
    private readonly StaticLinkRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private const string Refusal = "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n";
    private const string PageCsp = "default-src 'self'; img-src 'self'; style-src 'self'; script-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; object-src 'none'";

    private static byte[] Pattern(int length) => Enumerable.Range(0, length).Select(i => (byte)((i * 31 + i / 251) % 256)).ToArray();

    // ---- the good case: exact bytes and headers ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    public async Task The_page_is_sent_with_exactly_these_headers_and_exactly_these_bytes(string target)
    {
        var reply = await _rig.Fetch(_rig.Get(target));
        var body = _rig.ExpectedPage();

        Assert.Equal("HTTP/1.1 200 OK", reply.StatusLine);
        Assert.Equal(new[]
        {
            "Content-Type: text/html; charset=utf-8",
            $"Content-Length: {body.Length}",
            "Cache-Control: no-store",
            "X-Content-Type-Options: nosniff",
            "Cross-Origin-Resource-Policy: same-origin",
            "Referrer-Policy: no-referrer",
            $"Content-Security-Policy: {PageCsp}",
            "X-Frame-Options: DENY",
            "Connection: close",
        }, reply.HeaderLines);
        Assert.Equal(body, reply.Body);
        Assert.Contains($"<meta name=\"dla-ui-token\" content=\"{_rig.Access.Token}\">", Encoding.UTF8.GetString(reply.Body));
    }

    [Theory]
    [InlineData("js", "text/javascript; charset=utf-8", false)]
    [InlineData("css", "text/css; charset=utf-8", false)]
    [InlineData("png", "image/png", false)]
    [InlineData("svg", "image/svg+xml", true)]
    [InlineData("ico", "image/x-icon", false)]
    [InlineData("webp", "image/webp", false)]
    [InlineData("woff2", "font/woff2", false)]
    public async Task An_asset_is_sent_with_its_type_the_exact_headers_and_exactly_the_bytes_of_the_file(string extension, string contentType, bool isSvg)
    {
        var bytes = Pattern(300_000);                                           // bigger than one buffer, every byte value
        _rig.Ui.WriteAsset($"file-1.{extension}", bytes);

        var reply = await _rig.Fetch(_rig.Get($"/assets/file-1.{extension}"));

        Assert.Equal("HTTP/1.1 200 OK", reply.StatusLine);
        var expected = new List<string>
        {
            $"Content-Type: {contentType}",
            $"Content-Length: {bytes.Length}",
            "Cache-Control: no-store",
            "X-Content-Type-Options: nosniff",
            "Cross-Origin-Resource-Policy: same-origin",
            "Referrer-Policy: no-referrer",
        };
        if (isSvg) expected.Add("Content-Security-Policy: default-src 'none'; sandbox");
        expected.Add("Connection: close");
        Assert.Equal(expected, reply.HeaderLines);
        Assert.Equal(bytes, reply.Body);
    }

    [Fact]
    public async Task A_file_of_4_MB_arrives_whole()
    {
        var bytes = Pattern(4 * 1024 * 1024);
        _rig.Ui.WriteAsset("big-1.js", bytes);
        var reply = await _rig.Fetch(_rig.Get("/assets/big-1.js"), timeoutMs: 20000);
        Assert.Equal("HTTP/1.1 200 OK", reply.StatusLine);
        Assert.Equal(bytes, reply.Body);
    }

    [Fact]
    public async Task A_file_over_the_cap_is_refused_not_cut_off()
    {
        _rig.Ui.WriteAsset("huge-1.js", new byte[5 * 1024 * 1024 + 1]);
        Assert.Equal(Refusal, (await _rig.Fetch(_rig.Get("/assets/huge-1.js"))).Text);
    }

    [Fact]
    public async Task The_own_origin_is_accepted_and_so_is_no_origin_at_all()
    {
        _rig.Ui.WriteAsset("own-1.js", "x");
        foreach (var origin in new string?[] { null, _rig.OwnOrigin })
        {
            foreach (var target in new[] { "/", "/index.html", "/assets/own-1.js" })
            {
                var reply = await _rig.Fetch(_rig.Get(target, origin));
                Assert.Equal("HTTP/1.1 200 OK", reply.StatusLine);
                Assert.DoesNotContain("Access-Control", reply.Head);
            }
        }
    }

    [Fact]
    public async Task The_page_carries_the_current_secret_and_with_it_the_page_can_read_todays_numbers_as_it_will()
    {
        var page = Encoding.UTF8.GetString((await _rig.Fetch(_rig.Get("/"))).Body);
        var marker = "name=\"dla-ui-token\" content=\"";
        var start = page.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var token = page[start..page.IndexOf('"', start)];

        Assert.Equal(File.ReadAllText(_rig.Access.FilePath), token);            // the same secret the file holds (a throwaway file in a throwaway folder)
        var today = await _rig.Fetch(_rig.Get("/dashboard/today", extra: $"{UiAccess.TokenHeader}: {token}\r\n"));
        Assert.StartsWith("HTTP/1.1 200 OK", today.Text);
        Assert.DoesNotContain("Access-Control", today.Head);
    }

    [Fact]
    public async Task Several_requests_one_after_another_all_get_the_right_answer()
    {
        var bytes = Pattern(50_000);
        _rig.Ui.WriteAsset("seq-1.js", bytes);
        for (var i = 0; i < 40; i++)
        {
            var asset = i % 2 == 1;
            var reply = await _rig.Fetch(_rig.Get(asset ? "/assets/seq-1.js" : "/"));
            Assert.Equal("HTTP/1.1 200 OK", reply.StatusLine);
            Assert.Equal(asset ? bytes : _rig.ExpectedPage(), reply.Body);
        }
        Assert.Equal(Refusal, (await _rig.Fetch(_rig.Get("/nothing-here"))).Text);       // and the link is still healthy
    }

    [Fact]
    public async Task The_page_is_read_again_so_a_restart_with_a_new_secret_shows_at_once()
    {
        var before = Encoding.UTF8.GetString((await _rig.Fetch(_rig.Get("/"))).Body);
        _rig.Ui.Token = "N3wT0kenN3wT0kenN3wT0kenN3wT0kenN3wT0ken";
        var after = Encoding.UTF8.GetString((await _rig.Fetch(_rig.Get("/"))).Body);
        Assert.Contains(_rig.Access.Token, before);
        Assert.Contains("N3wT0kenN3wT0kenN3wT0kenN3wT0kenN3wT0ken", after);
        Assert.DoesNotContain(_rig.Access.Token, after);
    }

    // ---- many at once ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_burst_of_10_parallel_requests_never_gets_a_wrong_answer_and_the_dropped_ones_are_counted()
    {
        _rig.Ui.WriteAsset("busy-1.js", Pattern(200_000));
        var asset = Pattern(200_000);
        var answered = 0;
        var dropped = 0;
        for (var round = 0; round < 5; round++)
        {
            var replies = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
                Task.Run(() => _rig.Fetch(_rig.Get(i % 2 == 0 ? "/" : "/assets/busy-1.js")))));
            for (var i = 0; i < replies.Length; i++)
            {
                if (replies[i].NoAnswer) { dropped++; continue; }
                answered++;
                Assert.Equal("HTTP/1.1 200 OK", replies[i].StatusLine);
                Assert.Equal(i % 2 == 0 ? _rig.ExpectedPage() : asset, replies[i].Body);
            }
        }
        output.WriteLine($"5 bursts of 10 parallel requests: {answered} answered correctly, {dropped} dropped by the connection limit (MaxConnections 8).");
        Assert.True(answered > 0);
        Assert.Equal(50, answered + dropped);
    }

    [Fact]
    public async Task A_burst_of_6_parallel_requests_like_a_browser_opens_is_never_dropped()
    {
        _rig.Ui.WriteAsset("busy-2.js", Pattern(100_000));
        for (var round = 0; round < 5; round++)
        {
            var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => _rig.Fetch(_rig.Get(i % 2 == 0 ? "/" : "/assets/busy-2.js")))));
            Assert.All(replies, r => Assert.Equal("HTTP/1.1 200 OK", r.StatusLine));
        }
    }

    [Fact]
    public async Task Eight_idle_connections_use_every_slot_so_a_ninth_is_dropped_until_they_close()
    {
        // The limit (8 at once) existed before the dashboard files. A browser may keep spare connections open that send nothing, and each
        // one holds a slot until it closes or the 3 second request timeout ends it. This test records that behaviour; it does not change it.
        var idle = new List<TcpClient>();
        try
        {
            for (var i = 0; i < 8; i++)
            {
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, _rig.Port);
                idle.Add(client);
            }
            await Task.Delay(400);                                              // let the link count them

            Assert.True((await _rig.Fetch(_rig.Get("/"), timeoutMs: 2500)).NoAnswer);
        }
        finally
        {
            foreach (var client in idle) client.Dispose();
        }
        await Task.Delay(400);
        Assert.Equal("HTTP/1.1 200 OK", (await _rig.Fetch(_rig.Get("/"))).StatusLine);
    }

    // ---- everything that must stay refused ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("localhost:{p}")]
    [InlineData("LOCALHOST:{p}")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1:{q}")]
    [InlineData("127.0.0.1:0")]
    [InlineData("127.0.0.1:{p}0")]
    [InlineData("127.0.0.1:{p}.")]
    [InlineData("127.0.0.2:{p}")]
    [InlineData("0.0.0.0:{p}")]
    [InlineData("[::1]:{p}")]
    [InlineData("evil.example:{p}")]
    [InlineData("evil.example")]
    [InlineData("127.0.0.1.evil.example:{p}")]
    [InlineData("127.0.0.1:{p}@evil.example")]
    [InlineData("")]
    [InlineData(" ")]
    public async Task A_wrong_host_gets_nothing_for_every_dashboard_target(string hostTemplate)
    {
        var host = hostTemplate.Replace("{p}", _rig.Port.ToString()).Replace("{q}", (_rig.Port == 65535 ? 1 : _rig.Port + 1).ToString());
        _rig.Ui.WriteAsset("host-1.js", "x");
        foreach (var target in new[] { "/", "/index.html", "/assets/host-1.js" })
            Assert.Equal(Refusal, (await _rig.Fetch(_rig.Get(target, host: host))).Text);
    }

    [Fact]
    public async Task A_missing_host_header_gets_nothing()
    {
        foreach (var target in new[] { "/", "/index.html" })
            Assert.Equal(Refusal, (await _rig.Fetch(_rig.Get(target, host: null))).Text);
    }

    [Fact]
    public async Task A_repeated_host_header_gets_nothing()
    {
        var request = $"GET / HTTP/1.1\r\nHost: 127.0.0.1:{_rig.Port}\r\nHost: 127.0.0.1:{_rig.Port}\r\n\r\n";
        Assert.Equal(Refusal, (await _rig.Fetch(request)).Text);
    }

    [Theory]
    [InlineData("POST")] [InlineData("PUT")] [InlineData("DELETE")] [InlineData("PATCH")] [InlineData("HEAD")] [InlineData("OPTIONS")]
    [InlineData("TRACE")] [InlineData("CONNECT")] [InlineData("get")] [InlineData("GETX")]
    public async Task Only_GET_gets_a_dashboard_file(string method)
    {
        _rig.Ui.WriteAsset("method-1.js", "x");
        foreach (var target in new[] { "/", "/index.html", "/assets/method-1.js" })
        {
            var request = LinkTestData.Request(_rig.Port, method, target, origin: null, extra: "Content-Length: 0\r\n");
            var reply = await _rig.Fetch(request);
            Assert.Equal(Refusal, reply.Text);                                  // 403, no body, not even for HEAD
        }
    }

    [Fact]
    public async Task A_post_with_a_body_to_the_page_is_refused_and_stores_nothing()
    {
        const string body = "{\"x\":1}";
        var request = LinkTestData.Request(_rig.Port, "POST", "/", origin: null, extra: $"Content-Length: {body.Length}\r\n") + body;
        Assert.Equal(Refusal, (await _rig.Fetch(request)).Text);
        Assert.Equal(0, _rig.Sink.Appended);
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://evil.example")]
    [InlineData("null")]
    [InlineData("http://localhost:{p}")]
    [InlineData("http://127.0.0.1:{q}")]
    [InlineData("http://127.0.0.1")]
    [InlineData("https://127.0.0.1:{p}")]
    [InlineData("http://127.0.0.1:{p}/")]
    [InlineData("HTTP://127.0.0.1:{p}")]
    [InlineData("http://127.0.0.1:{p}.evil.example")]
    [InlineData("http://[::1]:{p}")]
    [InlineData("chrome-extension://abcdefghijklmnopabcdefghijklmnop")]        // even an allowlisted extension: it is not the dashboard
    [InlineData("moz-extension://123e4567-e89b-12d3-a456-426614174000")]
    [InlineData("")]
    public async Task A_foreign_origin_gets_nothing_and_never_a_cors_header(string originTemplate)
    {
        var origin = originTemplate.Replace("{p}", _rig.Port.ToString()).Replace("{q}", (_rig.Port == 65535 ? 1 : _rig.Port + 1).ToString());
        _rig.Ui.WriteAsset("origin-1.js", "x");
        foreach (var target in new[] { "/", "/index.html", "/assets/origin-1.js" })
        {
            var reply = await _rig.Fetch(_rig.Get(target, origin == "" ? null : origin, extra: origin == "" ? "Origin: \r\n" : ""));
            Assert.Equal(Refusal, reply.Text);
        }
    }

    [Fact]
    public async Task A_repeated_origin_header_gets_nothing()
    {
        var request = $"GET / HTTP/1.1\r\nHost: 127.0.0.1:{_rig.Port}\r\nOrigin: {_rig.OwnOrigin}\r\nOrigin: {_rig.OwnOrigin}\r\n\r\n";
        Assert.Equal(Refusal, (await _rig.Fetch(request)).Text);
    }

    [Theory]
    [InlineData("")]                                                            // no Origin
    [InlineData("OWN")]                                                         // the agent's own
    [InlineData("https://evil.example")]
    [InlineData("EXT")]
    public async Task A_request_for_the_page_that_also_carries_the_UI_token_still_gets_403(string origin)
    {
        _rig.Ui.WriteAsset("tok-1.js", "x");
        var actualOrigin = origin switch { "" => null, "OWN" => _rig.OwnOrigin, "EXT" => LinkTestData.ChromeOrigin, _ => origin };
        foreach (var token in new[] { _rig.Access.Token, "wrong-token-wrong-token-wrong-token-12" })
            foreach (var target in new[] { "/", "/index.html", "/assets/tok-1.js" })
            {
                var reply = await _rig.Fetch(_rig.Get(target, actualOrigin, extra: $"{UiAccess.TokenHeader}: {token}\r\n"));
                Assert.Equal(Refusal, reply.Text);
            }
    }

    [Fact]
    public async Task A_request_for_the_page_that_carries_an_extension_id_is_not_a_way_to_reports()
    {
        // the extension id opens the extension's routes only; for the page it changes nothing and for the reports the page's rules do not apply
        var withId = await _rig.Fetch(_rig.Get("/", extra: $"{LocalStatusLink.ExtensionIdHeader}: {LinkTestData.ChromeId}\r\n"));
        Assert.Equal("HTTP/1.1 200 OK", withId.StatusLine);
        Assert.Equal(Refusal, (await _rig.Fetch(_rig.Get("/dashboard/today", extra: $"{LocalStatusLink.ExtensionIdHeader}: {LinkTestData.ChromeId}\r\n"))).Text);
    }

    [Theory]
    // traversal and its disguises, sent as raw bytes. The outside file holds a known text that must never come back.
    [InlineData("/assets/../secret.txt")]
    [InlineData("/assets/../../secret.json")]
    [InlineData("/assets/../index.html")]
    [InlineData("/../secret.json")]
    [InlineData("/../../../../../../Windows/win.ini")]
    [InlineData("/assets/%2e%2e/secret.txt")]
    [InlineData("/assets/%2E%2E/%2E%2E/secret.json")]
    [InlineData("/assets/..%2fsecret.txt")]
    [InlineData("/assets/..%5csecret.txt")]
    [InlineData("/assets/%252e%252e/secret.txt")]
    [InlineData("/assets/%c0%ae%c0%ae/secret.txt")]
    [InlineData("/assets/..;/secret.txt")]
    [InlineData("/assets/....//secret.txt")]
    [InlineData("/assets\\..\\secret.txt")]
    [InlineData("/assets/..\\..\\secret.json")]
    [InlineData("\\assets\\a.js")]
    [InlineData("/assets/\\\\localhost\\c$\\Windows\\win.ini")]
    [InlineData("/assets/C:/Windows/win.ini")]
    [InlineData("/assets/C:\\Windows\\win.ini")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("/C:/Windows/win.ini")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("http://127.0.0.1/assets/../secret.txt")]
    [InlineData("//assets/a.js")]
    [InlineData("//secret.txt")]
    [InlineData("/./index.html")]
    [InlineData("/assets/./a.js")]
    [InlineData("/assets//a.js")]
    [InlineData("/assets/a.js/..")]
    [InlineData("/assets/a.js/../../secret.txt")]
    [InlineData("/assets/a.js::$DATA")]
    [InlineData("/assets/a.js:secret")]
    [InlineData("/assets/a.js.")]
    [InlineData("/assets/a.js%20")]
    [InlineData("/assets/a.js%00.png")]
    [InlineData("/assets/a.js\0")]
    [InlineData("/secret.txt")]
    [InlineData("/secret.json")]
    [InlineData("/assets")]
    [InlineData("/assets/")]
    [InlineData("/assets/*")]
    [InlineData("/assets/con.js")]
    [InlineData("/assets/NUL.png")]
    [InlineData("/assets/A.JS")]
    [InlineData("/ASSETS/a-1.js")]
    [InlineData("/INDEX.HTML")]
    [InlineData("/index.html?x=1")]
    [InlineData("/index.html#x")]
    [InlineData("/?a=b")]
    [InlineData("/index.html/")]
    [InlineData("/index.html%2f")]
    [InlineData("/%69ndex.html")]
    [InlineData("/%2f")]
    [InlineData("*")]
    [InlineData("")]
    public async Task Traversal_and_every_other_odd_target_gets_403_and_never_the_outside_file(string target)
    {
        _rig.Ui.WriteAsset("a-1.js", "x");
        var reply = await _rig.Fetch(LinkTestData.Request(_rig.Port, "GET", target, origin: null));

        Assert.Equal(Refusal, reply.Text);
        Assert.DoesNotContain(UiFolder.SecretText, reply.Text);
    }

    [Fact]
    public async Task A_target_that_is_too_long_or_has_a_space_in_it_gets_nothing_useful()
    {
        Assert.Equal(Refusal, (await _rig.Fetch(LinkTestData.Request(_rig.Port, "GET", "/assets/" + new string('a', 6000) + ".js", origin: null))).Text);
        var spaced = $"GET /assets/a b.js HTTP/1.1\r\nHost: 127.0.0.1:{_rig.Port}\r\n\r\n";
        Assert.Equal(Refusal, (await _rig.Fetch(spaced)).Text);
        var huge = $"GET /{new string('a', 20000)} HTTP/1.1\r\nHost: 127.0.0.1:{_rig.Port}\r\n\r\n";
        Assert.DoesNotContain("200 OK", (await _rig.Fetch(huge)).Text);        // over the header limit: the link just hangs up
    }

    [Fact]
    public async Task A_missing_file_gets_403_not_404()
    {
        Assert.Equal(Refusal, (await _rig.Fetch(_rig.Get("/assets/not-there-1.js"))).Text);
        File.Delete(Path.Combine(_rig.Ui.Folder, "index.html"));
        Assert.Equal(Refusal, (await _rig.Fetch(_rig.Get("/"))).Text);
        Assert.Equal(Refusal, (await _rig.Fetch(_rig.Get("/index.html"))).Text);
    }

    // ---- no CORS, ever ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task No_answer_about_a_dashboard_target_ever_holds_a_cors_header_whatever_is_asked()
    {
        _rig.Ui.WriteAsset("cors-1.js", "x");
        _rig.Ui.WriteAsset("cors-1.svg", "<svg/>");
        var origins = new string?[] { null, _rig.OwnOrigin, LinkTestData.ChromeOrigin, "https://evil.example" };
        var extras = new[] { "", $"{LocalStatusLink.ExtensionIdHeader}: {LinkTestData.ChromeId}\r\n", $"{UiAccess.TokenHeader}: {_rig.Access.Token}\r\n", "Access-Control-Request-Method: GET\r\n", "Access-Control-Request-Headers: x-dla-ui-token\r\n" };
        foreach (var origin in origins)
            foreach (var extra in extras)
                foreach (var target in new[] { "/", "/index.html", "/assets/cors-1.js", "/assets/cors-1.svg", "/assets/none-1.js" })
                {
                    var reply = await _rig.Fetch(_rig.Get(target, origin, extra));
                    Assert.DoesNotContain("Access-Control", reply.Text, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("Vary:", reply.Head, StringComparison.OrdinalIgnoreCase);
                }
        var preflight = LinkTestData.Request(_rig.Port, "OPTIONS", "/", origin: _rig.OwnOrigin, extra: "Access-Control-Request-Method: GET\r\n");
        Assert.Equal(Refusal, (await _rig.Fetch(preflight)).Text);
    }

    [Fact]
    public async Task The_link_still_answers_after_all_that()
    {
        var reply = await _rig.Fetch(_rig.Get("/status", LinkTestData.ChromeOrigin));
        Assert.StartsWith("HTTP/1.1 200 OK", reply.Text);
        Assert.Contains($"Access-Control-Allow-Origin: {LinkTestData.ChromeOrigin}", reply.Head);
    }
}

/// <summary>Every route that existed before still answers exactly as before, with the dashboard files wired in.</summary>
public class StaticLinkUnchangedTests : IDisposable
{
    private readonly StaticLinkRig _with = new(withFiles: true);
    private readonly StaticLinkRig _without = new(withFiles: false);

    public void Dispose()
    {
        _with.Dispose();
        _without.Dispose();
    }

    private const string ValidEventText =
        "{\"schema_version\":\"1\",\"source\":\"extension\",\"id\":\"evt-static-1\",\"start\":\"2026-10-27T09:00:00Z\",\"end\":\"2026-10-27T09:01:00Z\",\"duration_seconds\":60,\"domain\":\"example.com\",\"url\":\"https://example.com/\",\"title\":null,\"platform\":\"unknown\",\"activity_type\":\"webpage\"}";

    /// <summary>Requests of every kind that existed before the dashboard files, as (name, builder from a port to the raw request).</summary>
    private static IEnumerable<(string Name, Func<int, string> Build, int ExpectedStatus)> Matrix()
    {
        var ext = LinkTestData.ChromeOrigin;
        string[] reports = ["/reports/weekly/current", "/reports/weekly/previous", "/reports/monthly/current", "/reports/monthly/previous"];

        yield return ("ext origin GET /status", p => LinkTestData.Request(p, "GET", "/status", origin: ext), 200);
        yield return ("ext id GET /status", p => LinkTestData.Request(p, "GET", "/status", origin: null, extra: $"{LocalStatusLink.ExtensionIdHeader}: {LinkTestData.ChromeId}\r\n"), 200);
        foreach (var r in reports)
        {
            yield return ($"ext origin GET {r}", p => LinkTestData.Request(p, "GET", r, origin: ext), 200);
            yield return ($"ext id GET {r}", p => LinkTestData.Request(p, "GET", r, origin: null, extra: $"{LocalStatusLink.ExtensionIdHeader}: {LinkTestData.ChromeId}\r\n"), 200);
            yield return ($"no caller GET {r}", p => LinkTestData.Request(p, "GET", r, origin: null), 403);
            yield return ($"evil origin GET {r}", p => LinkTestData.Request(p, "GET", r, origin: "https://evil.example"), 403);
            yield return ($"ext origin POST {r}", p => LinkTestData.Request(p, "POST", r, origin: ext, extra: "Content-Length: 0\r\n"), 403);
        }
        yield return ("ext origin GET /dashboard/today (UI only)", p => LinkTestData.Request(p, "GET", "/dashboard/today", origin: ext), 403);
        yield return ("OPTIONS /events", p => LinkTestData.Request(p, "OPTIONS", "/events", origin: ext), 204);
        yield return ("OPTIONS /events no origin", p => LinkTestData.Request(p, "OPTIONS", "/events", origin: null), 403);
        yield return ("POST /events valid", p => LinkTestData.Request(p, "POST", "/events", origin: ext, extra: $"Content-Length: {ValidEventText.Length}\r\n") + ValidEventText, 200);
        yield return ("POST /events again (duplicate)", p => LinkTestData.Request(p, "POST", "/events", origin: ext, extra: $"Content-Length: {ValidEventText.Length}\r\n") + ValidEventText, 200);
        yield return ("POST /events bad body", p => LinkTestData.Request(p, "POST", "/events", origin: ext, extra: "Content-Length: 5\r\n") + "{bad}", 400);
        yield return ("POST /events empty", p => LinkTestData.Request(p, "POST", "/events", origin: ext, extra: "Content-Length: 0\r\n"), 400);
        yield return ("GET /events", p => LinkTestData.Request(p, "GET", "/events", origin: ext), 403);
        yield return ("GET /elsewhere", p => LinkTestData.Request(p, "GET", "/elsewhere", origin: ext), 403);
        yield return ("unknown extension id", p => LinkTestData.Request(p, "GET", "/status", origin: null, extra: $"{LocalStatusLink.ExtensionIdHeader}: {LinkTestData.OtherChromeId}\r\n"), 403);
        yield return ("evil origin GET /status", p => LinkTestData.Request(p, "GET", "/status", origin: "https://evil.example"), 403);
        yield return ("own origin GET /status", p => LinkTestData.Request(p, "GET", "/status", origin: $"http://127.0.0.1:{p}"), 403);
        yield return ("no caller GET /status", p => LinkTestData.Request(p, "GET", "/status", origin: null), 403);
        yield return ("wrong host GET /status", p => LinkTestData.Request(p, "GET", "/status", origin: ext, host: "localhost:1"), 403);
        yield return ("missing host GET /status", p => LinkTestData.Request(p, "GET", "/status", origin: ext, host: null), 403);
        yield return ("HEAD /status", p => LinkTestData.Request(p, "HEAD", "/status", origin: ext), 403);
        yield return ("page asked by an extension origin", p => LinkTestData.Request(p, "GET", "/", origin: ext), 403);
        yield return ("page with a wrong host", p => LinkTestData.Request(p, "GET", "/", origin: null, host: "localhost:1"), 403);
        yield return ("page asked with POST", p => LinkTestData.Request(p, "POST", "/", origin: null, extra: "Content-Length: 0\r\n"), 403);
        yield return ("repeated header", p => LinkTestData.Request(p, "GET", "/status", origin: ext, extra: "X-A: 1\r\nX-A: 2\r\n"), 403);
        yield return ("folded header", p => LinkTestData.Request(p, "GET", "/status", origin: ext, extra: "X-A: 1\r\n  folded\r\n"), 403);
        yield return ("http/2 version", p => LinkTestData.Request(p, "GET", "/status", origin: ext).Replace("HTTP/1.1", "HTTP/2.0"), 403);
    }

    /// <summary>The UI-token routes, built with the rig's secret.</summary>
    private static IEnumerable<(string Name, Func<StaticLinkRig, string> Build, int ExpectedStatus)> UiMatrix()
    {
        string[] reports = ["/reports/weekly/current", "/reports/weekly/previous", "/reports/monthly/current", "/reports/monthly/previous"];
        foreach (var r in reports)
            yield return ($"UI token GET {r}", g => LinkTestData.Request(g.Port, "GET", r, origin: null, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n"), 200);
        yield return ("UI token GET /dashboard/today", g => LinkTestData.Request(g.Port, "GET", "/dashboard/today", origin: null, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n"), 200);
        yield return ("UI token GET /status", g => LinkTestData.Request(g.Port, "GET", "/status", origin: null, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n"), 403);
        yield return ("UI token POST /events", g => LinkTestData.Request(g.Port, "POST", "/events", origin: null, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\nContent-Length: {ValidEventText.Length}\r\n") + ValidEventText, 403);
        yield return ("UI token POST /dashboard/today", g => LinkTestData.Request(g.Port, "POST", "/dashboard/today", origin: null, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\nContent-Length: 0\r\n"), 403);
        yield return ("UI token with an Origin", g => LinkTestData.Request(g.Port, "GET", "/reports/weekly/current", origin: LinkTestData.ChromeOrigin, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n"), 403);
        yield return ("UI token with the own Origin", g => LinkTestData.Request(g.Port, "GET", "/reports/weekly/current", origin: g.OwnOrigin, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n"), 403);
        yield return ("UI token wrong", g => LinkTestData.Request(g.Port, "GET", "/reports/weekly/current", origin: null, extra: $"{UiAccess.TokenHeader}: wrong-wrong-wrong-wrong-wrong-wrong-12345\r\n"), 403);
        yield return ("UI token empty", g => LinkTestData.Request(g.Port, "GET", "/reports/weekly/current", origin: null, extra: $"{UiAccess.TokenHeader}: \r\n"), 403);
        yield return ("UI token repeated", g => LinkTestData.Request(g.Port, "GET", "/reports/weekly/current", origin: null, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n{UiAccess.TokenHeader}: {g.Access.Token}\r\n"), 403);
        yield return ("UI token with an extension id", g => LinkTestData.Request(g.Port, "GET", "/status", origin: null, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n{LocalStatusLink.ExtensionIdHeader}: {LinkTestData.ChromeId}\r\n"), 403);
        yield return ("UI token wrong host", g => LinkTestData.Request(g.Port, "GET", "/reports/weekly/current", origin: null, host: "localhost:1", extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n"), 403);
        yield return ("UI token GET /", g => LinkTestData.Request(g.Port, "GET", "/", origin: null, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n"), 403);
        yield return ("UI token GET /index.html", g => LinkTestData.Request(g.Port, "GET", "/index.html", origin: null, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n"), 403);
        yield return ("UI token GET /assets/x", g => LinkTestData.Request(g.Port, "GET", "/assets/index-AbC123.js", origin: null, extra: $"{UiAccess.TokenHeader}: {g.Access.Token}\r\n"), 403);
    }

    [Fact]
    public async Task Every_route_that_existed_before_answers_byte_for_byte_the_same_with_and_without_the_dashboard_files()
    {
        var checkedCount = 0;
        foreach (var (name, build, expected) in Matrix())
        {
            var a = await _with.Fetch(build(_with.Port));
            var b = await _without.Fetch(build(_without.Port));
            Assert.True(a.Text == b.Text, $"{name}: the answers differ");
            Assert.True(a.StatusLine.StartsWith($"HTTP/1.1 {expected}"), $"{name}: expected {expected}, got {a.StatusLine}");
            checkedCount++;
        }
        foreach (var (name, build, expected) in UiMatrix())
        {
            var a = await _with.Fetch(build(_with));
            var b = await _without.Fetch(build(_without));
            Assert.True(a.Text == b.Text, $"{name}: the answers differ");
            Assert.True(a.StatusLine.StartsWith($"HTTP/1.1 {expected}"), $"{name}: expected {expected}, got {a.StatusLine}");
            checkedCount++;
        }
        Assert.True(checkedCount >= 60, $"only {checkedCount} requests were compared");
        Assert.Equal(_without.Sink.Appended, _with.Sink.Appended);              // the same events were stored
        Assert.Equal(1, _with.Sink.Appended);                                   // (one valid event; its repeat was a duplicate)
    }

    [Fact]
    public async Task The_extension_answers_keep_their_cors_headers_and_the_ui_answers_still_have_none()
    {
        var status = await _with.Fetch(LinkTestData.Request(_with.Port, "GET", "/status", origin: LinkTestData.ChromeOrigin));
        Assert.Contains($"Access-Control-Allow-Origin: {LinkTestData.ChromeOrigin}", status.Head);
        Assert.Contains("Vary: Origin", status.Head);
        Assert.Contains("application/json", status.Head);

        var report = await _with.Fetch(LinkTestData.Request(_with.Port, "GET", "/reports/weekly/current", origin: null, extra: $"{UiAccess.TokenHeader}: {_with.Access.Token}\r\n"));
        Assert.StartsWith("HTTP/1.1 200 OK", report.Text);
        Assert.DoesNotContain("Access-Control", report.Head);

        var options = await _with.Fetch(LinkTestData.Request(_with.Port, "OPTIONS", "/events", origin: LinkTestData.ChromeOrigin));
        Assert.StartsWith("HTTP/1.1 204", options.Text);
        Assert.Contains("Access-Control-Allow-Methods: POST, OPTIONS", options.Head);
    }

    [Fact]
    public async Task Before_the_user_agrees_reports_are_still_refused_and_the_page_is_still_served()
    {
        using var rig = new StaticLinkRig(agreed: false);
        Assert.Equal("HTTP/1.1 200 OK", (await rig.Fetch(rig.Get("/"))).StatusLine);                // the page holds no data of its own
        var report = await rig.Fetch(LinkTestData.Request(rig.Port, "GET", "/dashboard/today", origin: null, extra: $"{UiAccess.TokenHeader}: {rig.Access.Token}\r\n"));
        Assert.StartsWith("HTTP/1.1 403", report.Text);
    }

    [Fact]
    public async Task With_no_ui_folder_the_page_gets_403_and_the_extension_is_not_affected()
    {
        Directory.Delete(_with.Ui.Folder, recursive: true);
        Assert.StartsWith("HTTP/1.1 403", (await _with.Fetch(_with.Get("/"))).Text);
        Assert.StartsWith("HTTP/1.1 403", (await _with.Fetch(_with.Get("/assets/index-AbC123.js"))).Text);
        Assert.StartsWith("HTTP/1.1 200", (await _with.Fetch(LinkTestData.Request(_with.Port, "GET", "/status", origin: LinkTestData.ChromeOrigin))).Text);
    }

    // ---- the decision on its own (no socket) -------------------------------------------------------------------------------------------

    private static string Header(string raw) => raw[..raw.IndexOf("\r\n\r\n", StringComparison.Ordinal)];

    [Fact]
    public void Without_files_every_dashboard_target_is_the_same_403_as_before_and_the_old_answer_values_still_compare_equal()
    {
        var config = LinkTestData.Config(49721, LinkTestData.ChromeId);
        var status = new FixedStatus(new AgentStatus(true, true, 1));
        foreach (var target in new[] { "/", "/index.html", "/assets/index-AbC123.js" })
            Assert.Equal(new StatusAnswer(403, null, null), LocalStatusLink.Evaluate(Header(LinkTestData.Request(49721, "GET", target, origin: null)), config, status));

        Assert.Equal(new StatusAnswer(200, "{}", "o"), new StatusAnswer(200, "{}", "o", null));
        Assert.NotEqual(new StatusAnswer(200, "{}", "o"), new StatusAnswer(204, "{}", "o"));
    }

    [Fact]
    public void A_dashboard_answer_carries_the_file_and_nothing_else()
    {
        var config = LinkTestData.Config(49721, LinkTestData.ChromeId);
        var status = new FixedStatus(new AgentStatus(true, true, 1));
        var fake = new FakeFiles();
        var files = new Dla.Agent.Dashboard.StaticFiles(fake.Folder, () => "T0kenT0kenT0kenT0kenT0kenT0kenT0kenT0kenT0k");

        var answer = LocalStatusLink.Evaluate(Header(LinkTestData.Request(49721, "GET", "/", origin: null)), config, status, files: files);

        Assert.Equal(200, answer.Status);
        Assert.Null(answer.Json);
        Assert.Null(answer.CorsOrigin);
        Assert.NotNull(answer.File);
        fake.Dispose();
    }

    [Fact]
    public void A_cors_header_given_to_a_dashboard_file_is_dropped_when_the_answer_is_built()
    {
        var file = new Dla.Agent.Dashboard.StaticResponse("text/plain", "hi"u8.ToArray(),
            [new("Access-Control-Allow-Origin", "*"), new("access-control-allow-credentials", "true"), new("X-Ok", "1")]);

        var text = Encoding.ASCII.GetString(LocalStatusLink.BuildResponse(new StatusAnswer(200, null, null, file)));

        Assert.DoesNotContain("access-control", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 2\r\nX-Ok: 1\r\nConnection: close\r\n\r\nhi", text);
    }

    [Fact]
    public void The_json_answers_are_built_exactly_as_before()
    {
        var text = Encoding.ASCII.GetString(LocalStatusLink.BuildResponse(new StatusAnswer(200, "{\"a\":1}", "https://o.example")));
        Assert.Equal(
            "HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: 7\r\nAccess-Control-Allow-Origin: https://o.example\r\nVary: Origin\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n{\"a\":1}",
            text);
        Assert.Equal("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n",
            Encoding.ASCII.GetString(LocalStatusLink.BuildResponse(new StatusAnswer(403, null, null))));
    }

    private sealed class FakeFiles : IDisposable
    {
        private readonly TempData _data = new();
        public string Folder => Path.Combine(_data.Root, "ui");
        public FakeFiles()
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, "index.html"), UiFolder.DefaultIndex);
        }
        public void Dispose() => _data.Dispose();
    }
}

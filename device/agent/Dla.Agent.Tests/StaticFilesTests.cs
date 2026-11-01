using System.Diagnostics;
using System.Text;
using Dla.Agent.Dashboard;

namespace Dla.Agent.Tests;

/// <summary>
/// A throwaway "ui" folder in a throwaway root, with a "secret" file beside it that no request may ever reach.
/// Every file is made up. Nothing real is touched.
/// </summary>
internal sealed class UiFolder : IDisposable
{
    public const string DefaultToken = "T0kenT0kenT0kenT0kenT0kenT0kenT0kenT0kenT0k";
    public const string SecretText = "SECRET-OUTSIDE-THE-UI-FOLDER";
    public const string DefaultIndex =
        "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>test</title><script type=\"module\" src=\"/assets/index-AbC123.js\"></script></head><body><div id=\"root\"></div></body></html>";

    public TempData Data = new();
    public FakeLog Log = new();
    public string? Token = DefaultToken;
    public StaticFiles Files;

    public string Folder => Path.Combine(Data.Root, "ui");
    public string Assets => Path.Combine(Folder, "assets");

    public UiFolder(long? maxFile = null, long? maxIndex = null, bool makeIndex = true)
    {
        File.WriteAllText(Path.Combine(Data.Root, "secret.json"), SecretText);     // next to ui, outside it
        Directory.CreateDirectory(Assets);
        if (makeIndex) WriteIndex();
        File.WriteAllText(Path.Combine(Folder, "secret.txt"), SecretText);        // inside ui, but not index.html and not in assets
        Files = maxFile is null
            ? new StaticFiles(Folder, () => Token, Log)
            : new StaticFiles(Folder, () => Token, Log, maxFile.Value, maxIndex ?? StaticFiles.MaxIndexBytes);
    }

    public void WriteIndex(string html = DefaultIndex) => File.WriteAllText(Path.Combine(Folder, "index.html"), html, new UTF8Encoding(false));
    public string WriteAsset(string name, byte[] bytes) { var p = Path.Combine(Assets, name); File.WriteAllBytes(p, bytes); return p; }
    public string WriteAsset(string name, string text = "x") { var p = Path.Combine(Assets, name); File.WriteAllText(p, text); return p; }

    public StaticResponse? Get(string? target) => Files.Serve("GET", target);

    public static string BodyText(StaticResponse r) => Encoding.UTF8.GetString(r.Body);

    public void Dispose() => Data.Dispose();
}

public class StaticFilesTargetTests : IDisposable
{
    private readonly UiFolder _ui = new();

    public StaticFilesTargetTests()
    {
        foreach (var name in new[] { "a.js", "index-AbC123.js", "style-XyZ_9.css", "pic.png", "logo.svg", "fav.ico", "p.webp", "f.woff2", "a.b-c_d.js", "A.js" })
            _ui.WriteAsset(name);
        // files that exist but must never be served (not an allowed type)
        foreach (var name in new[] { "x.exe", "page.html", "data.json", "a.map", "readme.txt", "Makefile", "a.JS", "a.Js", "b.PNG" })
            _ui.WriteAsset(name);
        // files whose names the name rules must refuse: they EXIST, so only the name rules (not the file listing) keep them out
        foreach (var name in new[] { "a b.js", "a+b.js", "a~1.js", "a$.js", "a;b.js", "é.js", "aé.js", "-a.js", "_a.js", ".a.js", "a..js", "up-1.JS", "up-2.Js" })
            _ui.WriteAsset(name);
        Directory.CreateDirectory(Path.Combine(_ui.Assets, "sub"));
        File.WriteAllText(Path.Combine(_ui.Assets, "sub", "deep.js"), "x");
        File.WriteAllText(Path.Combine(_ui.Folder, "other.js"), "x");
    }

    public void Dispose() => _ui.Dispose();

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/assets/a.js")]
    [InlineData("/assets/index-AbC123.js")]
    [InlineData("/assets/style-XyZ_9.css")]
    [InlineData("/assets/pic.png")]
    [InlineData("/assets/logo.svg")]
    [InlineData("/assets/fav.ico")]
    [InlineData("/assets/p.webp")]
    [InlineData("/assets/f.woff2")]
    [InlineData("/assets/a.b-c_d.js")]
    public void The_allowed_targets_for_files_that_exist_are_served(string target)
    {
        Assert.NotNull(_ui.Get(target));
    }

    [Theory]
    // not a path of the dashboard at all
    [InlineData("")] [InlineData(" ")] [InlineData("index.html")] [InlineData("assets/a.js")] [InlineData("*")]
    [InlineData("/status")] [InlineData("/events")] [InlineData("/dashboard/today")] [InlineData("/reports/weekly/current")]
    [InlineData("/ui-access.token")] [InlineData("/favicon.ico")] [InlineData("/robots.txt")] [InlineData("/.git/config")]
    [InlineData("/ui/index.html")] [InlineData("/secret.txt")] [InlineData("/other.js")] [InlineData("/secret.json")]
    [InlineData("http://127.0.0.1:49721/")] [InlineData("http://127.0.0.1:49721/index.html")]
    // the index in other spellings
    [InlineData("/index.htm")] [InlineData("/INDEX.HTML")] [InlineData("/Index.html")] [InlineData("/index.html/")]
    [InlineData("/index.html?x=1")] [InlineData("/index.html#a")] [InlineData("/?")] [InlineData("/?x=1")] [InlineData("/#a")]
    [InlineData("//")] [InlineData("//index.html")] [InlineData("/./index.html")] [InlineData("/../index.html")] [InlineData("/index.html%00")]
    [InlineData("/index.html ")] [InlineData(" /index.html")] [InlineData("/index.html.")]
    // the assets folder itself, and its neighbours
    [InlineData("/assets")] [InlineData("/assets/")] [InlineData("/assets//a.js")] [InlineData("/ASSETS/a.js")] [InlineData("/Assets/a.js")]
    [InlineData("/assets/sub")] [InlineData("/assets/sub/")] [InlineData("/assets/sub/deep.js")] [InlineData("/assets/deep.js")]
    public void Other_targets_are_not_served(string target)
    {
        Assert.Null(_ui.Get(target));
    }

    [Theory]
    // traversal, written the ways a request can carry it (the text is never decoded, so every form is just "not allowed")
    [InlineData("/assets/..")] [InlineData("/assets/.")] [InlineData("/assets/../index.html")] [InlineData("/assets/../secret.txt")]
    [InlineData("/assets/../../secret.json")] [InlineData("/assets/../../../secret.json")] [InlineData("/assets/a.js/../a.js")]
    [InlineData("/assets/%2e%2e/index.html")] [InlineData("/assets/%2E%2E/index.html")] [InlineData("/assets/%2e%2e%2f%2e%2e%2fsecret.json")]
    [InlineData("/assets/..%2findex.html")] [InlineData("/assets/..%2Findex.html")] [InlineData("/assets/..%5cindex.html")]
    [InlineData("/assets/..%5Cindex.html")] [InlineData("/assets/.%2e/index.html")] [InlineData("/assets/%2e./index.html")]
    [InlineData("/assets/%252e%252e/index.html")] [InlineData("/assets/..;/index.html")] [InlineData("/assets/....//index.html")]
    [InlineData(@"/assets/..\index.html")] [InlineData(@"/assets\a.js")] [InlineData(@"\assets\a.js")] [InlineData(@"/assets/..\..\secret.json")]
    [InlineData(@"/assets/\\server\share\a.js")] [InlineData(@"/assets/C:\Windows\win.ini")] [InlineData("/assets/C:/Windows/win.ini")]
    [InlineData("/assets/c:x.js")] [InlineData("/assets/file:///C:/x.js")]
    [InlineData("/assets/sub/../a.js")] [InlineData("/assets/sub/x.js/../../a.js")] [InlineData("/assets/a.js/b.js")] [InlineData("/assets/a.js/")]
    // any percent sign: even a harmless encoded letter is refused
    [InlineData("/assets/%61.js")] [InlineData("/assets/a%2ejs")] [InlineData("/assets/a.js%00")] [InlineData("/assets/a%00.js")] [InlineData("/assets/a.j%73")]
    // query, fragment, streams, trailing dot or space, odd characters
    [InlineData("/assets/a.js?v=1")] [InlineData("/assets/a.js#x")] [InlineData("/assets/a.js?")] [InlineData("/assets/a.js::$DATA")]
    [InlineData("/assets/a.js:stream")] [InlineData("/assets/a.js.")] [InlineData("/assets/a.js ")] [InlineData("/assets/ a.js")]
    [InlineData("/assets/a.js\t")] [InlineData("/assets/a.js\r\n")] [InlineData("/assets/a\0.js")] [InlineData("/assets/\0a.js")] [InlineData("/assets/a.js\0")]
    [InlineData("/assets/a b.js")] [InlineData("/assets/a+b.js")] [InlineData("/assets/a~1.js")] [InlineData("/assets/a$.js")] [InlineData("/assets/a;b.js")]
    [InlineData("/assets/é.js")] [InlineData("/assets/a\u00e9.js")] [InlineData("/assets/a\u202e.js")] [InlineData("/assets/\uff0e\uff0e/a.js")] [InlineData("/assets/a\u2215b.js")]
    public void Traversal_encoded_backslash_absolute_and_stream_forms_are_not_served(string target)
    {
        Assert.Null(_ui.Get(target));
        // and no answer, whatever it is, ever holds the outside file
        var any = _ui.Get(target);
        if (any is not null) Assert.DoesNotContain(UiFolder.SecretText, UiFolder.BodyText(any));
    }

    [Theory]
    [InlineData("/assets/a")]                    // no extension
    [InlineData("/assets/.js")]                  // nothing before the extension
    [InlineData("/assets/-a.js")]                // must start with a letter or digit
    [InlineData("/assets/_a.js")]
    [InlineData("/assets/.a.js")]
    [InlineData("/assets/a..js")]
    [InlineData("/assets/a.js.js.")]
    [InlineData("/assets/js")]
    [InlineData("/assets/a b.js")]               // these files exist (see the constructor): only the name rules refuse them
    [InlineData("/assets/a+b.js")]
    [InlineData("/assets/a~1.js")]
    [InlineData("/assets/a$.js")]
    [InlineData("/assets/a;b.js")]
    [InlineData("/assets/é.js")]
    [InlineData("/assets/aé.js")]
    [InlineData("/assets/b.js")]                // a good name, but this one does not exist
    [InlineData("/assets/missing.js")]           // a good name, no such file
    [InlineData("/assets/A.JS")]
    [InlineData("/assets/up-1.JS")]              // the extension must be lower case, even though these files exist
    [InlineData("/assets/up-2.Js")]
    [InlineData("/assets/a.JS")]
    [InlineData("/assets/a.Js")]
    [InlineData("/assets/b.PNG")]
    [InlineData("/assets/x.exe")]                // exists, but not an allowed type
    [InlineData("/assets/page.html")]
    [InlineData("/assets/data.json")]
    [InlineData("/assets/a.map")]
    [InlineData("/assets/readme.txt")]
    [InlineData("/assets/Makefile")]
    [InlineData("/assets/a.exe")]
    [InlineData("/assets/a.dll")]
    [InlineData("/assets/a.bat")]
    [InlineData("/assets/a.ps1")]
    [InlineData("/assets/a.config")]
    [InlineData("/assets/a.db")]
    [InlineData("/assets/a.token")]
    [InlineData("/assets/a.jsx")]
    [InlineData("/assets/a.mjs")]
    public void Names_that_do_not_fit_the_pattern_or_are_not_an_allowed_type_are_not_served(string target)
    {
        Assert.Null(_ui.Get(target));
    }

    [Theory]
    [InlineData("/assets/con.js")] [InlineData("/assets/CON.js")] [InlineData("/assets/Con.css")] [InlineData("/assets/prn.png")]
    [InlineData("/assets/aux.css")] [InlineData("/assets/nul.png")] [InlineData("/assets/NUL.svg")] [InlineData("/assets/com1.js")]
    [InlineData("/assets/COM9.js")] [InlineData("/assets/com0.js")] [InlineData("/assets/lpt1.css")] [InlineData("/assets/LPT9.svg")]
    [InlineData("/assets/con.x.js")] [InlineData("/assets/nul.min.css")]
    public void Windows_device_names_are_not_served_with_or_without_an_extension(string target)
    {
        Assert.Null(_ui.Get(target));
        Assert.True(StaticFiles.IsReservedDeviceName(target["/assets/".Length..target.IndexOf('.', "/assets/".Length)]));
    }

    [Theory]
    [InlineData("conf")] [InlineData("console")] [InlineData("auxiliary")] [InlineData("nulls")] [InlineData("com10")] [InlineData("com")]
    [InlineData("lpt")] [InlineData("comx")] [InlineData("index")] [InlineData("")]
    public void Names_that_only_look_like_device_names_are_not_reserved(string stem)
    {
        Assert.False(StaticFiles.IsReservedDeviceName(stem));
    }

    [Fact]
    public void A_name_of_exactly_100_characters_fits_and_101_does_not()
    {
        var ok = new string('a', 96) + ".js";                    // 99
        var ok100 = new string('a', 97) + ".js";                 // 100
        var tooLong = new string('a', 98) + ".js";               // 101
        Assert.True(StaticFiles.IsAllowedAssetName(ok, out _));
        Assert.True(StaticFiles.IsAllowedAssetName(ok100, out var ext));
        Assert.Equal("js", ext);
        Assert.False(StaticFiles.IsAllowedAssetName(tooLong, out _));
        _ui.WriteAsset(ok100);
        Assert.NotNull(_ui.Get("/assets/" + ok100));
        Assert.Null(_ui.Get("/assets/" + tooLong));
        Assert.Null(_ui.Get("/assets/" + new string('a', 5000) + ".js"));
        Assert.Null(_ui.Get("/" + new string('a', 100000)));
    }

    [Fact]
    public void A_null_target_gives_nothing()
    {
        Assert.Null(_ui.Files.Serve("GET", null));
    }

    [Theory]
    [InlineData("POST")] [InlineData("PUT")] [InlineData("DELETE")] [InlineData("PATCH")] [InlineData("HEAD")] [InlineData("OPTIONS")]
    [InlineData("TRACE")] [InlineData("CONNECT")] [InlineData("get")] [InlineData("Get")] [InlineData("GET ")] [InlineData(" GET")] [InlineData("")]
    [InlineData(null)]
    public void Only_GET_is_served(string? method)
    {
        Assert.Null(_ui.Files.Serve(method, "/"));
        Assert.Null(_ui.Files.Serve(method, "/index.html"));
        Assert.Null(_ui.Files.Serve(method, "/assets/a.js"));
        Assert.NotNull(_ui.Files.Serve("GET", "/assets/a.js"));      // control: the same request with GET
    }

    [Fact]
    public void The_name_rules_in_one_place()
    {
        Assert.True(StaticFiles.IsAllowedAssetName("index-DjoBFR-Z.js", out var js));
        Assert.Equal("js", js);
        Assert.True(StaticFiles.IsAllowedAssetName("instagram-BPQ3K29S.png", out var png));
        Assert.Equal("png", png);
        Assert.True(StaticFiles.IsAllowedAssetName("index-DjoBFR-Z.css", out var css));
        Assert.Equal("css", css);
        foreach (var bad in new[] { "", "a", "ab", "abc", ".js", "a.", "a.js.", "a..js", "-a.js", "a/b.js", "a\\b.js", "a b.js", "a.exe", "a.JS", "con.js" })
            Assert.False(StaticFiles.IsAllowedAssetName(bad, out var e) || e != "", bad);
    }
}

public class StaticFilesContentTests : IDisposable
{
    private readonly UiFolder _ui = new();
    public void Dispose() => _ui.Dispose();

    private static byte[] AllByteValues() => Enumerable.Range(0, 256).Select(i => (byte)i).Concat(Enumerable.Range(0, 300).Select(i => (byte)(i * 7))).ToArray();

    [Theory]
    [InlineData("js", "text/javascript; charset=utf-8")]
    [InlineData("css", "text/css; charset=utf-8")]
    [InlineData("png", "image/png")]
    [InlineData("svg", "image/svg+xml")]
    [InlineData("ico", "image/x-icon")]
    [InlineData("webp", "image/webp")]
    [InlineData("woff2", "font/woff2")]
    public void Each_allowed_type_is_sent_with_its_content_type_and_exactly_the_bytes_of_the_file(string extension, string contentType)
    {
        var bytes = AllByteValues();
        _ui.WriteAsset($"file-1.{extension}", bytes);

        var response = _ui.Get($"/assets/file-1.{extension}");

        Assert.NotNull(response);
        Assert.Equal(contentType, response!.ContentType);
        Assert.Equal(bytes, response.Body);
    }

    [Fact]
    public void The_list_of_allowed_types_is_exactly_this_and_nothing_else()
    {
        Assert.Equal(new[] { "css", "ico", "js", "png", "svg", "webp", "woff2" }, StaticFiles.ContentTypes.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("html", StaticFiles.ContentTypes.Keys);       // html is only ever the index
        Assert.DoesNotContain("json", StaticFiles.ContentTypes.Keys);
        Assert.DoesNotContain("map", StaticFiles.ContentTypes.Keys);
        Assert.DoesNotContain("exe", StaticFiles.ContentTypes.Keys);
        Assert.DoesNotContain(StaticFiles.ContentTypes.Values, v => v.Contains("octet-stream") || v.Contains('*'));
    }

    [Fact]
    public void An_empty_asset_is_served_as_an_empty_body()
    {
        _ui.WriteAsset("empty.js", "");
        var response = _ui.Get("/assets/empty.js");
        Assert.NotNull(response);
        Assert.Empty(response!.Body);
    }

    [Fact]
    public void Index_is_html_utf8_and_both_spellings_give_the_same_page()
    {
        var a = _ui.Get("/");
        var b = _ui.Get("/index.html");
        Assert.Equal("text/html; charset=utf-8", a!.ContentType);
        Assert.Equal(a.Body, b!.Body);
    }

    [Fact]
    public void Asset_files_are_never_changed_even_if_they_look_like_pages_or_hold_the_token_word()
    {
        const string text = "<head></head> dla-ui-token <head>";
        _ui.WriteAsset("looks-like-page.js", text);
        _ui.WriteAsset("looks-like-page.css", text);
        _ui.WriteAsset("looks-like-page.svg", text);
        foreach (var ext in new[] { "js", "css", "svg" })
        {
            var response = _ui.Get($"/assets/looks-like-page.{ext}")!;
            Assert.Equal(text, UiFolder.BodyText(response));
            Assert.DoesNotContain(UiFolder.DefaultToken, UiFolder.BodyText(response));
        }
    }

    // ---- headers -------------------------------------------------------------------------------------------------------------------

    private static string? Header(StaticResponse r, string name) =>
        r.Headers.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).SingleOrDefault();

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/assets/a-1.js")]
    [InlineData("/assets/a-1.css")]
    [InlineData("/assets/a-1.png")]
    [InlineData("/assets/a-1.svg")]
    [InlineData("/assets/a-1.ico")]
    [InlineData("/assets/a-1.webp")]
    [InlineData("/assets/a-1.woff2")]
    public void Every_answer_has_no_store_nosniff_same_origin_resource_policy_and_no_referrer(string target)
    {
        foreach (var ext in StaticFiles.ContentTypes.Keys) _ui.WriteAsset($"a-1.{ext}");

        var response = _ui.Get(target)!;

        Assert.Equal("no-store", Header(response, "Cache-Control"));
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("same-origin", Header(response, "Cross-Origin-Resource-Policy"));
        Assert.Equal("no-referrer", Header(response, "Referrer-Policy"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/assets/a-1.js")]
    [InlineData("/assets/a-1.css")]
    [InlineData("/assets/a-1.png")]
    [InlineData("/assets/a-1.svg")]
    public void No_answer_ever_carries_a_cors_cookie_or_cache_friendly_header(string target)
    {
        foreach (var ext in StaticFiles.ContentTypes.Keys) _ui.WriteAsset($"a-1.{ext}");

        var response = _ui.Get(target)!;

        foreach (var (name, value) in response.Headers)
        {
            Assert.DoesNotContain("Access-Control", name, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual("Set-Cookie", name, StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual("Vary", name, StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual("ETag", name, StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual("Last-Modified", name, StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual("Content-Type", name, StringComparer.OrdinalIgnoreCase);       // the link writes these itself
            Assert.NotEqual("Content-Length", name, StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual("Connection", name, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("*", value);
        }
        Assert.Equal(response.Headers.Count, response.Headers.Select(h => h.Key.ToLowerInvariant()).Distinct().Count());     // no header twice
    }

    [Fact]
    public void The_page_gets_exactly_the_agreed_content_security_policy_and_no_framing()
    {
        var response = _ui.Get("/")!;

        Assert.Equal(
            "default-src 'self'; img-src 'self'; style-src 'self'; script-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; object-src 'none'",
            Header(response, "Content-Security-Policy"));
        Assert.Equal(StaticFiles.PageContentSecurityPolicy, Header(response, "Content-Security-Policy"));
        Assert.Equal("DENY", Header(response, "X-Frame-Options"));
    }

    [Fact]
    public void The_policy_allows_the_pages_own_files_only()
    {
        var policy = StaticFiles.PageContentSecurityPolicy;
        Assert.Contains("img-src 'self';", policy);
        Assert.Contains("style-src 'self';", policy);
        Assert.Contains("script-src 'self';", policy);
        Assert.Contains("default-src 'self';", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        foreach (var weakening in new[] { "unsafe-inline", "unsafe-eval", "data:", "blob:", "http:", "https:", "ws:", "*", "strict-dynamic", "nonce", "report" })
            Assert.DoesNotContain(weakening, policy);
        // each source list holds exactly 'self'
        foreach (var directive in policy.Split("; "))
        {
            var parts = directive.Split(' ');
            if (parts[0] is "img-src" or "style-src" or "script-src" or "default-src") Assert.Equal(new[] { "'self'" }, parts.Skip(1).ToArray());
        }
    }

    [Fact]
    public void Only_the_page_and_svg_files_carry_a_content_security_policy()
    {
        foreach (var ext in StaticFiles.ContentTypes.Keys) _ui.WriteAsset($"a-1.{ext}");
        foreach (var ext in StaticFiles.ContentTypes.Keys)
        {
            var response = _ui.Get($"/assets/a-1.{ext}")!;
            var expected = ext == "svg" ? StaticFiles.SvgContentSecurityPolicy : null;
            Assert.Equal(expected, Header(response, "Content-Security-Policy"));
            Assert.Null(Header(response, "X-Frame-Options"));
        }
        Assert.Equal("default-src 'none'; sandbox", StaticFiles.SvgContentSecurityPolicy);
    }
}

public class StaticFilesTokenTests : IDisposable
{
    private readonly UiFolder _ui = new();
    public void Dispose() => _ui.Dispose();

    private static string Meta(string token) => $"<meta name=\"dla-ui-token\" content=\"{token}\">";

    [Fact]
    public void The_token_meta_tag_goes_right_after_the_opening_head_tag_exactly_once()
    {
        var page = UiFolder.BodyText(_ui.Get("/")!);

        Assert.Equal(UiFolder.DefaultIndex.Replace("<head>", "<head>" + Meta(UiFolder.DefaultToken)), page);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "dla-ui-token"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, System.Text.RegularExpressions.Regex.Escape(UiFolder.DefaultToken)));
        Assert.StartsWith("<!doctype html><html lang=\"en\"><head><meta name=\"dla-ui-token\" content=\"" + UiFolder.DefaultToken + "\">", page);
    }

    [Theory]
    [InlineData("<HEAD>")]
    [InlineData("<Head>")]
    [InlineData("<head >")]
    [InlineData("<head lang=\"en\">")]
    [InlineData("<head\n  data-x=\"1\"\n>")]
    [InlineData("<head/>")]
    public void The_head_tag_is_found_in_other_spellings(string head)
    {
        _ui.WriteIndex($"<!doctype html><html>{head}<title>t</title></head><body></body></html>");

        var page = UiFolder.BodyText(_ui.Get("/")!);

        Assert.Contains(head + Meta(UiFolder.DefaultToken), page);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, "dla-ui-token"));
    }

    [Fact]
    public void A_header_element_is_not_a_head_element()
    {
        Assert.Equal(-1, StaticFiles.FindEndOfHeadTag("<html><body><header>x</header></body></html>"));
        Assert.Equal(-1, StaticFiles.FindEndOfHeadTag("<headline>"));
        Assert.Equal("<header></header><head>".Length, StaticFiles.FindEndOfHeadTag("<header></header><head><title>"));
        Assert.Equal(-1, StaticFiles.FindEndOfHeadTag("<head"));
        Assert.Equal(-1, StaticFiles.FindEndOfHeadTag(""));
    }

    [Fact]
    public void A_page_with_no_head_is_not_served_and_that_is_logged_once_without_any_path_or_token()
    {
        _ui.WriteIndex("<!doctype html><html><body>no head here</body></html>");

        Assert.Null(_ui.Get("/"));
        Assert.Null(_ui.Get("/index.html"));
        Assert.Null(_ui.Get("/"));

        var line = Assert.Single(_ui.Log.Lines);
        Assert.Contains("no head element", line);
        Assert.DoesNotContain(UiFolder.DefaultToken, line);
        Assert.DoesNotContain(_ui.Folder, line);
        Assert.DoesNotContain(_ui.Data.Root, line);
    }

    [Fact]
    public void The_token_is_asked_for_on_every_request_so_a_new_token_is_used_at_once()
    {
        const string second = "N3wT0kenN3wT0kenN3wT0kenN3wT0kenN3wT0ken";
        Assert.Contains(Meta(UiFolder.DefaultToken), UiFolder.BodyText(_ui.Get("/")!));

        _ui.Token = second;                                                     // the agent restarted and made a new secret

        var page = UiFolder.BodyText(_ui.Get("/")!);
        Assert.Contains(Meta(second), page);
        Assert.DoesNotContain(UiFolder.DefaultToken, page);
    }

    [Fact]
    public void The_page_is_read_again_on_every_request()
    {
        Assert.Contains("<title>test</title>", UiFolder.BodyText(_ui.Get("/")!));
        _ui.WriteIndex(UiFolder.DefaultIndex.Replace("<title>test</title>", "<title>changed</title>"));
        Assert.Contains("<title>changed</title>", UiFolder.BodyText(_ui.Get("/")!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("fifteen-chars-x")]                                              // 15 characters: one short of the minimum
    public void A_missing_or_too_short_token_gives_the_page_without_the_meta_tag_and_one_log_line(string? token)
    {
        _ui.Token = token;

        var response = _ui.Get("/");

        Assert.NotNull(response);
        Assert.Equal(UiFolder.DefaultIndex, UiFolder.BodyText(response!));
        Assert.DoesNotContain("dla-ui-token", UiFolder.BodyText(response!));
        _ui.Get("/");
        Assert.Single(_ui.Log.Lines);
        Assert.Contains("no usable token", _ui.Log.Lines[0]);
    }

    [Theory]
    [InlineData("\"><script>alert(1)</script>")]
    [InlineData("abcdefghijklmnopqrstuvwxyz\">")]
    [InlineData("abcdefghijklmnop qrstuvwxyz")]
    [InlineData("abcdefghijklmnopqrstuvwxyz\n")]
    [InlineData("abcdefghijklmnopqrstuvwxyz'")]
    [InlineData("abcdefghijklmnopqrstuvwxyz\"")]
    [InlineData("abcdefghijklmnopqrstuvwxyz>")]
    [InlineData("abcdefghijklmnopqrstuvwxyz;")]
    [InlineData("abcdefghijklmnopqrstuvwxyz&")]
    [InlineData("abcdefghijklmnopqrstuvwxyz%")]
    [InlineData("abcdefghijklmnopqrstuvwxyz.")]
    [InlineData("abcdefghijklmnopqrstuvwxyz\0")]
    [InlineData("abcdefghijklmnopqrstuvwxyz<")]
    [InlineData("abcdefghijklmnopqrstuvwxyz&amp;")]
    [InlineData("abcdefghijklmnopqrstuvwxyzé")]
    [InlineData("abcdefghijklmnopqrstuvwxyz=")]
    [InlineData("abcdefghijklmnopqrstuvwxyz+/")]
    public void A_token_with_any_other_character_is_never_put_into_the_page(string token)
    {
        _ui.Token = token;

        var page = UiFolder.BodyText(_ui.Get("/")!);

        Assert.Equal(UiFolder.DefaultIndex, page);
        Assert.DoesNotContain("<script>alert", page);
        Assert.DoesNotContain(_ui.Log.Lines, line => line.Contains(token));
    }

    [Fact]
    public void A_token_of_128_characters_is_the_longest_and_16_the_shortest_accepted()
    {
        Assert.True(StaticFiles.IsUsableToken(new string('a', 16)));
        Assert.True(StaticFiles.IsUsableToken(new string('a', 128)));
        Assert.False(StaticFiles.IsUsableToken(new string('a', 15)));
        Assert.False(StaticFiles.IsUsableToken(new string('a', 129)));
        Assert.True(StaticFiles.IsUsableToken("A-b_C-d_0123456789"));
        Assert.False(StaticFiles.IsUsableToken(null));
        _ui.Token = new string('a', 16);
        Assert.Contains(Meta(new string('a', 16)), UiFolder.BodyText(_ui.Get("/")!));
    }

    [Fact]
    public void A_real_ui_access_token_is_accepted()
    {
        using var data = new TempData();
        var access = Dla.Agent.Link.UiAccess.Create(data.DataDir)!;
        Assert.True(StaticFiles.IsUsableToken(access.Token));
        _ui.Token = access.Token;
        Assert.Contains(Meta(access.Token), UiFolder.BodyText(_ui.Get("/")!));
        access.Remove();
    }

    [Fact]
    public void The_token_never_reaches_a_log_a_header_or_any_other_file()
    {
        _ui.WriteAsset("main-1.js", "console.log('hi')");
        var page = _ui.Get("/")!;
        var asset = _ui.Get("/assets/main-1.js")!;
        _ui.WriteIndex("<html><body>no head</body></html>");
        Assert.Null(_ui.Get("/"));                                               // a refused page logs a line

        Assert.NotEmpty(_ui.Log.Lines);
        Assert.DoesNotContain(_ui.Log.Lines, line => line.Contains(UiFolder.DefaultToken));
        Assert.Contains(UiFolder.DefaultToken, UiFolder.BodyText(page));         // control: the page does hold it
        Assert.DoesNotContain(page.Headers, h => h.Value.Contains(UiFolder.DefaultToken) || h.Key.Contains(UiFolder.DefaultToken));
        Assert.DoesNotContain(UiFolder.DefaultToken, UiFolder.BodyText(asset));
        Assert.DoesNotContain(asset.Headers, h => h.Value.Contains(UiFolder.DefaultToken));
        Assert.DoesNotContain(UiFolder.DefaultToken, File.ReadAllText(Path.Combine(_ui.Assets, "main-1.js")));      // the files on disk are untouched
        Assert.DoesNotContain(UiFolder.DefaultToken, File.ReadAllText(Path.Combine(_ui.Folder, "index.html")));
    }

    [Fact]
    public void The_page_keeps_a_utf8_byte_order_mark_and_non_ascii_text()
    {
        File.WriteAllBytes(Path.Combine(_ui.Folder, "index.html"), new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("<head><title>café ✓</title></head>")).ToArray());

        var page = UiFolder.BodyText(_ui.Get("/")!);

        Assert.Contains("café ✓", page);
        Assert.Contains(Meta(UiFolder.DefaultToken), page);
    }
}

public class StaticFilesListingTests : IDisposable
{
    private readonly UiFolder _ui = new();
    public void Dispose() => _ui.Dispose();

    [Fact]
    public void The_request_is_only_a_key_into_a_fresh_listing_so_a_new_file_is_found_and_a_deleted_one_is_gone()
    {
        Assert.Null(_ui.Get("/assets/late-1.js"));
        _ui.WriteAsset("late-1.js", "x");
        Assert.NotNull(_ui.Get("/assets/late-1.js"));
        File.Delete(Path.Combine(_ui.Assets, "late-1.js"));
        Assert.Null(_ui.Get("/assets/late-1.js"));
    }

    [Fact]
    public void Names_are_matched_exactly_including_letter_case()
    {
        _ui.WriteAsset("Mixed-Case.js", "x");
        Assert.NotNull(_ui.Get("/assets/Mixed-Case.js"));
        Assert.Null(_ui.Get("/assets/mixed-case.js"));
        Assert.Null(_ui.Get("/assets/MIXED-CASE.js"));
    }

    [Fact]
    public void An_index_file_with_other_letter_case_is_not_the_index()
    {
        using var other = new UiFolder(makeIndex: false);
        File.WriteAllText(Path.Combine(other.Folder, "Index.html"), UiFolder.DefaultIndex);
        File.WriteAllText(Path.Combine(other.Folder, "INDEX.HTM"), UiFolder.DefaultIndex);
        Assert.Null(other.Get("/"));
        Assert.Null(other.Get("/index.html"));
    }

    [Fact]
    public void There_is_no_directory_listing_and_no_fallback_to_the_index()
    {
        _ui.WriteAsset("one-1.js");
        _ui.WriteAsset("two-2.css");
        foreach (var target in new[] { "/assets", "/assets/", "/assets/*", "/assets/?", "/assets/*.js", "/ui/", "/ui", "/assets/index.html", "/anything", "/assets/nothing-here.js" })
            Assert.Null(_ui.Get(target));
    }

    [Fact]
    public void Files_in_sub_folders_and_in_the_ui_root_other_than_the_index_are_out_of_reach()
    {
        Directory.CreateDirectory(Path.Combine(_ui.Assets, "sub"));
        File.WriteAllText(Path.Combine(_ui.Assets, "sub", "deep-1.js"), "x");
        File.WriteAllText(Path.Combine(_ui.Folder, "root-1.js"), "x");
        foreach (var target in new[] { "/assets/sub/deep-1.js", "/assets/deep-1.js", "/root-1.js", "/assets/root-1.js", "/secret.txt", "/assets/secret.txt" })
            Assert.Null(_ui.Get(target));
    }

    [Fact]
    public void A_folder_with_a_file_like_name_is_not_a_file()
    {
        Directory.CreateDirectory(Path.Combine(_ui.Assets, "folder-1.js"));
        Assert.Null(_ui.Get("/assets/folder-1.js"));
        Directory.CreateDirectory(Path.Combine(_ui.Folder, "sub"));
        using var other = new UiFolder(makeIndex: false);
        Directory.CreateDirectory(Path.Combine(other.Folder, "index.html"));       // index.html is a folder
        Assert.Null(other.Get("/"));
    }

    [Fact]
    public void Hidden_and_system_files_are_left_out()
    {
        var hidden = _ui.WriteAsset("hidden-1.js");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var system = _ui.WriteAsset("system-1.js");
        File.SetAttributes(system, FileAttributes.System);
        _ui.WriteAsset("normal-1.js");
        Assert.Null(_ui.Get("/assets/hidden-1.js"));
        Assert.Null(_ui.Get("/assets/system-1.js"));
        Assert.NotNull(_ui.Get("/assets/normal-1.js"));
    }

    [Fact]
    public void A_read_only_file_is_served()
    {
        var path = _ui.WriteAsset("ro-1.js");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        Assert.NotNull(_ui.Get("/assets/ro-1.js"));
        File.SetAttributes(path, FileAttributes.Normal);
    }

    [Fact]
    public void Many_requests_at_once_all_get_the_right_answer()
    {
        var bytes = Enumerable.Range(0, 5000).Select(i => (byte)(i % 251)).ToArray();
        _ui.WriteAsset("busy-1.js", bytes);

        var results = new StaticResponse?[200];
        Parallel.For(0, results.Length, i => results[i] = i % 2 == 0 ? _ui.Get("/assets/busy-1.js") : _ui.Get("/"));

        for (var i = 0; i < results.Length; i++)
        {
            Assert.NotNull(results[i]);
            if (i % 2 == 0) Assert.Equal(bytes, results[i]!.Body);
            else Assert.Contains(UiFolder.DefaultToken, UiFolder.BodyText(results[i]!));
        }
    }

    // ---- the second layer ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(@"C:\a\ui\assets\x.js", true)]
    [InlineData(@"C:\a\ui\index.html", true)]
    [InlineData(@"C:\a\UI\Assets\X.JS", true)]
    [InlineData(@"C:\a\ui\assets\..\index.html", true)]
    [InlineData(@"C:\a\ui2\x.js", false)]                                        // a sibling that starts with the same letters
    [InlineData(@"C:\a\ui-old\x.js", false)]
    [InlineData(@"C:\a\ui\..\secret.json", false)]
    [InlineData(@"C:\a\ui\assets\..\..\secret.json", false)]
    [InlineData(@"C:\a\secret.json", false)]
    [InlineData(@"C:\a\ui", false)]                                              // the folder itself is not a file inside it
    [InlineData(@"D:\a\ui\x.js", false)]
    [InlineData(@"C:\a\u\x.js", false)]
    public void Only_a_path_inside_the_ui_folder_passes_the_second_check(string path, bool inside)
    {
        Assert.Equal(inside, StaticFiles.IsInside(@"C:\a\ui", path));
        Assert.Equal(inside, StaticFiles.IsInside(@"C:\a\ui\", path));          // a trailing separator on the root changes nothing
    }
}

public class StaticFilesFailureTests : IDisposable
{
    private readonly UiFolder _ui = new();
    public void Dispose() => _ui.Dispose();

    [Fact]
    public void The_size_caps_are_5_MB_for_files_and_256_KB_for_the_page()
    {
        Assert.Equal(5L * 1024 * 1024, StaticFiles.MaxFileBytes);
        Assert.Equal(256L * 1024, StaticFiles.MaxIndexBytes);
    }

    [Fact]
    public void A_file_at_the_cap_is_served_and_one_byte_more_is_not()
    {
        using var small = new UiFolder(maxFile: 100, maxIndex: 400);
        small.WriteAsset("exact-1.js", new byte[100]);
        small.WriteAsset("over-1.js", new byte[101]);
        Assert.Equal(100, small.Get("/assets/exact-1.js")!.Body.Length);
        Assert.Null(small.Get("/assets/over-1.js"));
    }

    [Fact]
    public void A_page_at_the_index_cap_is_served_and_one_byte_more_is_not()
    {
        using var small = new UiFolder(maxFile: 100, maxIndex: 400);
        var head = "<head></head>";
        small.WriteIndex(head + new string('x', 400 - head.Length));
        Assert.NotNull(small.Get("/"));
        small.WriteIndex(head + new string('x', 401 - head.Length));
        Assert.Null(small.Get("/"));
    }

    [Fact]
    public void A_file_that_is_locked_by_another_program_gives_nothing_and_no_exception_and_works_again_when_released()
    {
        var path = _ui.WriteAsset("locked-1.js", "data");
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            StaticResponse? response = null;
            Assert.Null(Record.Exception(() => response = _ui.Get("/assets/locked-1.js")));
            Assert.Null(response);
        }
        Assert.NotNull(_ui.Get("/assets/locked-1.js"));
    }

    [Fact]
    public void A_locked_page_gives_nothing_and_no_exception()
    {
        var index = Path.Combine(_ui.Folder, "index.html");
        using (new FileStream(index, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            StaticResponse? response = null;
            Assert.Null(Record.Exception(() => response = _ui.Get("/")));
            Assert.Null(response);
        }
        Assert.NotNull(_ui.Get("/"));
    }

    [Fact]
    public void A_file_that_is_being_written_with_sharing_denied_is_not_half_served()
    {
        var path = Path.Combine(_ui.Assets, "growing-1.js");
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        writer.Write(new byte[10]);
        writer.Flush();
        Assert.Null(_ui.Get("/assets/growing-1.js"));
    }

    [Fact]
    public void A_missing_ui_folder_gives_nothing_for_everything_and_no_exception()
    {
        using var data = new TempData();
        var files = new StaticFiles(Path.Combine(data.Root, "no-such-ui"), () => UiFolder.DefaultToken);
        foreach (var target in new[] { "/", "/index.html", "/assets/a-1.js" })
            Assert.Null(Record.Exception(() => Assert.Null(files.Serve("GET", target))));
    }

    [Fact]
    public void A_ui_folder_without_an_assets_folder_still_serves_the_page_and_nothing_else()
    {
        Directory.Delete(_ui.Assets, recursive: true);
        Assert.NotNull(_ui.Get("/"));
        Assert.Null(_ui.Get("/assets/index-AbC123.js"));
    }

    [Fact]
    public void An_empty_ui_folder_gives_nothing()
    {
        using var data = new TempData();
        Directory.CreateDirectory(Path.Combine(data.Root, "ui"));
        var files = new StaticFiles(Path.Combine(data.Root, "ui"), () => UiFolder.DefaultToken);
        Assert.Null(files.Serve("GET", "/"));
        Assert.Null(files.Serve("GET", "/assets/a-1.js"));
    }

    [Fact]
    public void A_ui_that_is_a_file_gives_nothing()
    {
        using var data = new TempData();
        File.WriteAllText(Path.Combine(data.Root, "ui"), "a file where the folder should be");
        Assert.Null(new StaticFiles(Path.Combine(data.Root, "ui"), () => UiFolder.DefaultToken).Serve("GET", "/"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ui")]
    [InlineData(@"..\ui")]
    [InlineData(@".\ui")]
    [InlineData("bad\0folder")]
    public void An_empty_relative_or_impossible_folder_gives_nothing_and_no_exception(string folder)
    {
        var files = new StaticFiles(folder, () => UiFolder.DefaultToken);
        Assert.Null(Record.Exception(() => Assert.Null(files.Serve("GET", "/"))));
        Assert.Null(files.Serve("GET", "/assets/a-1.js"));
    }

    [Fact]
    public void A_relative_folder_that_really_holds_the_files_is_still_not_used()
    {
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), _ui.Folder);
        if (Path.IsPathRooted(relative)) return;                                  // another drive: there is no relative form to test
        Assert.True(File.Exists(Path.Combine(relative, "index.html")), "the premise: the relative path does find the file");
        Assert.Null(new StaticFiles(relative, () => UiFolder.DefaultToken).Serve("GET", "/"));
    }

    [Fact]
    public void A_throwing_token_source_never_escapes()
    {
        var files = new StaticFiles(_ui.Folder, () => throw new InvalidOperationException("boom"));
        StaticResponse? response = null;
        Assert.Null(Record.Exception(() => response = files.Serve("GET", "/")));
        Assert.Null(response);                                                    // nothing is served rather than a page with a wrong token
        _ui.WriteAsset("plain-1.js");
        Assert.NotNull(files.Serve("GET", "/assets/plain-1.js"));                 // files that carry no token do not need one
    }
}

/// <summary>Links (junctions and symbolic links) are never followed. These tests make real ones; if Windows will not make one here, that test does nothing.</summary>
public class StaticFilesLinkTests : IDisposable
{
    private readonly UiFolder _ui = new();
    public void Dispose()
    {
        // remove the links themselves first, so deleting the root can never reach what they point at
        foreach (var link in new[] { Path.Combine(_ui.Data.Root, "ui"), _ui.Assets })
            if (Directory.Exists(link) && new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(link, recursive: false);
        _ui.Dispose();
    }

    private static bool TryMakeJunction(string link, string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            process.WaitForExit(15000);
            return Directory.Exists(link) && new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception) { return false; }
    }

    [Fact]
    public void An_assets_folder_that_is_a_junction_to_somewhere_else_is_not_followed()
    {
        var outside = Path.Combine(_ui.Data.Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "stolen-1.js"), UiFolder.SecretText);
        Directory.Delete(_ui.Assets, recursive: true);
        Assert.True(TryMakeJunction(_ui.Assets, outside), "the premise: Windows made the junction");
        Assert.True(File.Exists(Path.Combine(_ui.Assets, "stolen-1.js")), "the premise: the file is reachable through the junction");

        Assert.Null(_ui.Get("/assets/stolen-1.js"));
        Assert.NotNull(_ui.Get("/"));                                            // the page itself is still a normal file
    }

    [Fact]
    public void A_ui_folder_that_is_a_junction_is_not_followed()
    {
        var real = Path.Combine(_ui.Data.Root, "real-ui");
        Directory.Move(_ui.Folder, real);
        Assert.True(TryMakeJunction(_ui.Folder, real), "the premise: Windows made the junction");
        Assert.True(File.Exists(Path.Combine(_ui.Folder, "index.html")), "the premise: the page is reachable through the junction");

        Assert.Null(_ui.Get("/"));
        Assert.Null(_ui.Get("/assets/index-AbC123.js"));
    }

    [Fact]
    public void A_file_that_is_a_symbolic_link_is_not_followed()
    {
        var target = Path.Combine(_ui.Data.Root, "outside-1.js");
        File.WriteAllText(target, UiFolder.SecretText);
        try { File.CreateSymbolicLink(Path.Combine(_ui.Assets, "link-1.js"), target); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return; }     // this PC does not allow it

        Assert.Null(_ui.Get("/assets/link-1.js"));
        _ui.WriteAsset("real-1.js");
        Assert.NotNull(_ui.Get("/assets/real-1.js"));
    }

    [Fact]
    public void An_index_that_is_a_symbolic_link_is_not_followed()
    {
        var target = Path.Combine(_ui.Data.Root, "outside-index.html");
        File.WriteAllText(target, UiFolder.DefaultIndex);
        File.Delete(Path.Combine(_ui.Folder, "index.html"));
        try { File.CreateSymbolicLink(Path.Combine(_ui.Folder, "index.html"), target); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return; }

        Assert.Null(_ui.Get("/"));
    }

    [Fact]
    public void An_ordinary_folder_and_ordinary_files_are_not_mistaken_for_links()
    {
        Assert.False(StaticFiles.IsLink(new DirectoryInfo(_ui.Folder)));
        Assert.False(StaticFiles.IsLink(new FileInfo(Path.Combine(_ui.Folder, "index.html"))));
    }
}

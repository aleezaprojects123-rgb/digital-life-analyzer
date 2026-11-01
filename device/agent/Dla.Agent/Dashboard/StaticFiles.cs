using System.Text;

namespace Dla.Agent.Dashboard;

/// <summary>What the link sends back for a dashboard file: the type, the bytes and the extra headers. The status is always 200.</summary>
/// <param name="Headers">Everything except Content-Type, Content-Length and Connection, which the link writes itself. Never a CORS header.</param>
public sealed record StaticResponse(string ContentType, byte[] Body, IReadOnlyList<KeyValuePair<string, string>> Headers);

/// <summary>
/// Gives out the files of the dashboard: the "ui" folder next to the program. It is built to answer ONLY a small, fixed set of
/// requests and to say nothing (null, which the link turns into its usual 403) for everything else.
///
/// THE RULES
///  1. Only GET. Only these exact request targets: "/" and "/index.html" (both mean ui\index.html) and "/assets/&lt;name&gt;" where the
///     name is 4 to 100 characters of A-Z a-z 0-9 . _ - , starts with a letter or digit, has no "..", ends in one of the allowed
///     extensions (in lower case), and does not start with a Windows device name (CON, NUL, COM1 ...). The raw text is judged AS IT
///     CAME: it is never decoded, so "%2e%2e", "%5c", a backslash, a colon (alternate data streams), a query, a fragment, "//", upper
///     case and non-ASCII text are all simply "not allowed".
///  2. The request text is NOT used to build a path. It is only a key to look up in a fresh, non-recursive listing of ui\ and
///     ui\assets\ (an exact, case-sensitive name match), so no request can name a file the listing does not contain, and nothing
///     outside those two folders can be reached. Links (symbolic links, junctions), hidden and system files and folders are left
///     out of the listing. As a second layer the found file's full path must lie inside the ui folder.
///  3. There is no directory listing, no index fallback, no guessing of a type: an unknown extension is refused.
///  4. A file larger than the cap is refused, and a file that is locked, unreadable or vanishing gives null. Nothing here throws.
///  5. Only for index.html: <c>&lt;meta name="dla-ui-token" content="TOKEN"&gt;</c> is put right after the opening head tag, with the
///     current token, so the page can send X-DLA-UI-Token on its own requests. The page is re-read on every request, so the token is
///     always the current one, and the token is never cached, logged or put into any other file.
///  6. Every answer carries no-store, nosniff, Cross-Origin-Resource-Policy: same-origin and no-referrer, and NEVER a CORS header,
///     so no other web page can read what is served here.
///
/// This class knows nothing about sockets, Host or Origin: the link decides whether to ask it (see LocalStatusLink).
/// </summary>
public sealed class StaticFiles
{
    public const long MaxFileBytes = 5L * 1024 * 1024;
    public const long MaxIndexBytes = 256L * 1024;
    public const string TokenMetaName = "dla-ui-token";
    public const string IndexName = "index.html";
    public const string AssetsFolderName = "assets";
    public const string HtmlContentType = "text/html; charset=utf-8";

    /// <summary>
    /// The page's content security policy: its own files only. Images, styles and scripts come from the page's own address and from
    /// nowhere else; there is no inline script, no data: address, no framing, no form and no base address.
    /// </summary>
    public const string PageContentSecurityPolicy =
        "default-src 'self'; img-src 'self'; style-src 'self'; script-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; object-src 'none'";

    /// <summary>An SVG shown on its own may not run anything.</summary>
    public const string SvgContentSecurityPolicy = "default-src 'none'; sandbox";

    /// <summary>The only file types served from ui\assets\, by (lower case) extension. Nothing else is ever served.</summary>
    public static IReadOnlyDictionary<string, string> ContentTypes { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["js"] = "text/javascript; charset=utf-8",
        ["css"] = "text/css; charset=utf-8",
        ["png"] = "image/png",
        ["svg"] = "image/svg+xml",
        ["ico"] = "image/x-icon",
        ["webp"] = "image/webp",
        ["woff2"] = "font/woff2",
    };

    private readonly string _uiFolder;
    private readonly Func<string?> _token;
    private readonly IAgentLog? _log;
    private readonly long _maxFileBytes;
    private readonly long _maxIndexBytes;
    private int _loggedNoHead, _loggedNoToken;

    /// <param name="uiFolder">The ui folder (an absolute path; anything else counts as missing).</param>
    /// <param name="token">Asked on every index.html request: the current UI token, or null when there is none.</param>
    public StaticFiles(string uiFolder, Func<string?> token, IAgentLog? log = null)
        : this(uiFolder, token, log, MaxFileBytes, MaxIndexBytes) { }

    /// <summary>Only tests change the caps (to small numbers), so they need no huge files.</summary>
    internal StaticFiles(string uiFolder, Func<string?> token, IAgentLog? log, long maxFileBytes, long maxIndexBytes)
    {
        _uiFolder = uiFolder;
        _token = token;
        _log = log;
        _maxFileBytes = maxFileBytes;
        _maxIndexBytes = maxIndexBytes;
    }

    /// <summary>
    /// The file for this request, or null when this is not a request for a dashboard file or it can not be served (the caller then
    /// carries on exactly as it did before this class existed, which ends in its usual refusal).
    /// </summary>
    /// <param name="method">The request method, exactly as sent.</param>
    /// <param name="target">The request target, exactly as sent (never decoded or trimmed).</param>
    public StaticResponse? Serve(string? method, string? target)
    {
        try
        {
            if (!string.Equals(method, "GET", StringComparison.Ordinal) || target is null) return null;

            bool isIndex;
            string key, extension;
            if (target is "/" or "/index.html")
            {
                isIndex = true;
                key = IndexName;
                extension = "html";
            }
            else if (target.StartsWith("/assets/", StringComparison.Ordinal) && IsAllowedAssetName(target[8..], out extension))
            {
                isIndex = false;
                key = target[8..];
            }
            else
            {
                return null;
            }

            var root = Root();
            if (root is null) return null;
            var files = List(isIndex ? root : Path.Combine(root, AssetsFolderName));
            if (files is null || !files.TryGetValue(key, out var file) || !IsInside(root, file.FullName)) return null;

            var cap = isIndex ? _maxIndexBytes : _maxFileBytes;
            var bytes = Read(file, cap);
            if (bytes is null) return null;

            if (isIndex)
            {
                var page = InsertToken(bytes);
                return page is null ? null : new StaticResponse(HtmlContentType, page, HeadersFor(extension));
            }

            return new StaticResponse(ContentTypes[extension], bytes, HeadersFor(extension));
        }
        catch (Exception)
        {
            return null;   // whatever went wrong, a request for a file must never take the agent down
        }
    }

    // ---- the request text -------------------------------------------------------------------------------------------------------------

    /// <summary>True for a name the assets folder may hold: see rule 1. The extension (lower case) is returned.</summary>
    internal static bool IsAllowedAssetName(string name, out string extension)
    {
        extension = "";
        if (name.Length is < 4 or > 100) return false;
        if (!char.IsAsciiLetterOrDigit(name[0])) return false;
        foreach (var c in name)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')) return false;
        if (name.Contains("..", StringComparison.Ordinal)) return false;

        var lastDot = name.LastIndexOf('.');
        if (lastDot <= 0 || lastDot == name.Length - 1) return false;
        var ext = name[(lastDot + 1)..];
        if (!ContentTypes.ContainsKey(ext)) return false;

        if (IsReservedDeviceName(name[..name.IndexOf('.')])) return false;
        extension = ext;
        return true;
    }

    /// <summary>Windows treats CON, PRN, AUX, NUL, COM0-9 and LPT0-9 (with or without an extension) as devices, not files.</summary>
    internal static bool IsReservedDeviceName(string stem)
    {
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)) return true;
        return stem.Length == 4 && char.IsAsciiDigit(stem[3]) &&
               (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase));
    }

    // ---- the files --------------------------------------------------------------------------------------------------------------------

    /// <summary>The full path of the ui folder, or null when it is not an absolute path to a real folder that is not a link.</summary>
    private string? Root()
    {
        if (string.IsNullOrWhiteSpace(_uiFolder) || !Path.IsPathRooted(_uiFolder)) return null;
        var full = Path.GetFullPath(_uiFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dir = new DirectoryInfo(full);
        return dir.Exists && !IsLink(dir) ? full : null;
    }

    /// <summary>
    /// A fresh listing of ONE folder, files only, not going into sub-folders. Links, hidden and system files are left out.
    /// null when the folder is missing or is a link. Names are kept exactly as the file system reports them.
    /// </summary>
    private static Dictionary<string, FileInfo>? List(string folder)
    {
        var dir = new DirectoryInfo(folder);
        if (!dir.Exists || IsLink(dir)) return null;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System,
        };
        var files = new Dictionary<string, FileInfo>(StringComparer.Ordinal);
        foreach (var file in dir.EnumerateFiles("*", options))
            if (!IsLink(file)) files[file.Name] = file;
        return files;
    }

    /// <summary>
    /// True for symbolic links and junctions. (Not for every reparse point: a OneDrive "online-only" file is one, but it is a normal
    /// file that Windows fetches when it is read, and a dashboard inside a OneDrive folder must keep working.) A link that can not
    /// be examined counts as a link.
    /// </summary>
    internal static bool IsLink(FileSystemInfo info)
    {
        try { return info.LinkTarget is not null; }
        catch (Exception) { return true; }
    }

    /// <summary>The second layer: the path must lie inside the root (the root ends with a separator, so a sibling "ui2" does not count).</summary>
    internal static bool IsInside(string root, string path)
    {
        var prefix = Path.GetFullPath(root);
        if (!prefix.EndsWith(Path.DirectorySeparatorChar)) prefix += Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>All of the file, or null: too big, locked, unreadable, vanished, changed while reading. Never throws.</summary>
    private static byte[]? Read(FileInfo file, long cap)
    {
        try
        {
            file.Refresh();
            if (!file.Exists || file.Length > cap) return null;
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
            if (stream.Length > cap) return null;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- index.html and the token -----------------------------------------------------------------------------------------------------

    /// <summary>index.html with the token meta tag after the opening head tag. null (and one log line, once) when it has no head.</summary>
    private byte[]? InsertToken(byte[] indexBytes)
    {
        var html = Encoding.UTF8.GetString(indexBytes);
        var token = _token();
        var tokenUsable = IsUsableToken(token);
        if (!tokenUsable && Interlocked.Exchange(ref _loggedNoToken, 1) == 0)
            _log?.Write("The dashboard page is served without access to the reports (no usable token).");

        var headEnd = FindEndOfHeadTag(html);
        if (headEnd < 0)
        {
            if (Interlocked.Exchange(ref _loggedNoHead, 1) == 0)
                _log?.Write("The dashboard page has no head element, so it can not be served.");
            return null;
        }

        if (!tokenUsable) return indexBytes;   // the page loads; its report calls will be refused, which it shows
        return Encoding.UTF8.GetBytes(html.Insert(headEnd, $"<meta name=\"{TokenMetaName}\" content=\"{token}\">"));
    }

    /// <summary>The token is exactly what UiAccess makes: letters, digits, "_" and "-". Anything else is never put into a page.</summary>
    internal static bool IsUsableToken(string? token)
    {
        if (token is null || token.Length is < 16 or > 128) return false;
        foreach (var c in token)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) return false;
        return true;
    }

    /// <summary>The position just after the ">" of the first opening head tag (not "header"), or -1.</summary>
    internal static int FindEndOfHeadTag(string html)
    {
        var from = 0;
        while (true)
        {
            var open = html.IndexOf("<head", from, StringComparison.OrdinalIgnoreCase);
            if (open < 0) return -1;
            var after = open + "<head".Length;
            if (after < html.Length && (html[after] is '>' or '/' || char.IsWhiteSpace(html[after])))
            {
                var close = html.IndexOf('>', after);
                return close < 0 ? -1 : close + 1;
            }
            from = after;
        }
    }

    // ---- headers ----------------------------------------------------------------------------------------------------------------------

    private static List<KeyValuePair<string, string>> HeadersFor(string extension)
    {
        var headers = new List<KeyValuePair<string, string>>
        {
            new("Cache-Control", "no-store"),                       // index.html holds a token that changes with every start
            new("X-Content-Type-Options", "nosniff"),               // a file is only ever treated as the type it was sent as
            new("Cross-Origin-Resource-Policy", "same-origin"),     // no other site can embed or read it
            new("Referrer-Policy", "no-referrer"),
        };
        if (extension == "html")
        {
            headers.Add(new("Content-Security-Policy", PageContentSecurityPolicy));
            headers.Add(new("X-Frame-Options", "DENY"));
        }
        else if (extension == "svg")
        {
            headers.Add(new("Content-Security-Policy", SvgContentSecurityPolicy));
        }
        return headers;
    }
}

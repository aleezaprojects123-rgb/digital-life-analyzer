using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dla.Agent.Link;

/// <summary>
/// The one place for the link's settings: the port and the list of extensions allowed to ask for the status.
///
/// The port is a constant because the extension's manifest will hard-code the same address.
/// The allowlist is <see cref="BuiltInExtensionIds"/> plus whatever is listed in %LocalAppData%\DigitalLifeAnalyzer\agent-link.json:
///
///   { "allowedExtensionIds": [ "abcdefghijklmnopabcdefghijklmnop" ] }
///
/// The file only ADDS IDs; it can not remove a built-in one. A missing, unreadable or corrupt file adds nothing, and any
/// entry that does not look like a real extension ID is ignored. The file is never created by the agent.
/// </summary>
public sealed partial class AgentLinkConfig
{
    public const int DefaultPort = 49721;
    public const string FileName = "agent-link.json";

    /// <summary>
    /// The extensions allowed without any setup. The one here is computed by the browser from the "key" in
    /// device/extension/manifest.json, so the released zip loaded unpacked has this ID on every PC.
    /// The Chrome Web Store ID will be added here later, once the store has assigned it.
    /// </summary>
    public static IReadOnlyList<string> BuiltInExtensionIds { get; } = ["facfnlbfamjpolgenifllpjedenekdlb"];

    /// <summary>The only address the link listens on. It is this PC and nothing else.</summary>
    public const string LoopbackHost = "127.0.0.1";

    /// <summary>
    /// The address of the dashboard the agent offers on its own link: http://127.0.0.1:{port}/ . It is built here, from the port,
    /// so no other file has to repeat the number. It has no path, query or user data.
    /// </summary>
    public static string DashboardAddress(int port) => $"http://{LoopbackHost}:{port}/";
    private const int MaxFileBytes = 16 * 1024;

    private const string ChromeScheme = "chrome-extension://";   // Chrome and Edge
    private const string FirefoxScheme = "moz-extension://";     // Firefox-style

    [GeneratedRegex("^[a-p]{32}$")]
    private static partial Regex ChromeIdShape();

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    private static partial Regex FirefoxIdShape();

    public AgentLinkConfig(int port, IEnumerable<string> allowedExtensionIds)
    {
        Port = port;
        AllowedExtensionIds = allowedExtensionIds.Where(IsPlausibleId).ToHashSet(StringComparer.Ordinal);
    }

    public int Port { get; }

    /// <summary>The allowed extension IDs, all lowercase and well formed.</summary>
    public IReadOnlySet<string> AllowedExtensionIds { get; }

    public static string FilePath(string dataDir) => Path.Combine(dataDir, FileName);

    /// <summary>The default port, and the built-in IDs plus those from the file (if there is a usable one).</summary>
    public static AgentLinkConfig Load(string dataDir) => new(DefaultPort, BuiltInExtensionIds.Concat(ReadIds(FilePath(dataDir))));

    private static bool IsPlausibleId(string id) => ChromeIdShape().IsMatch(id) || FirefoxIdShape().IsMatch(id);

    private static string[] ReadIds(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > MaxFileBytes) return [];

            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
            if (!doc.RootElement.TryGetProperty("allowedExtensionIds", out var list) || list.ValueKind != JsonValueKind.Array) return [];

            return list.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!.Trim().ToLowerInvariant())
                .Where(IsPlausibleId)
                .Distinct()
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return [];   // unreadable or corrupt: nothing is added
        }
    }

    /// <summary>
    /// For extension requests that carry no Origin header (browsers leave it off a same-origin-style GET from an
    /// extension that has a host permission). The extension names itself in the X-DLA-Extension-Id header instead.
    /// True only if the value is exactly a well-formed id that is in the allowlist (lowercase, no spaces).
    /// A web page cannot send this header without a CORS preflight, and the preflight (OPTIONS) is refused.
    /// </summary>
    public bool TryGetAllowedId(string? idHeader, out string id)
    {
        id = "";
        if (string.IsNullOrEmpty(idHeader) || idHeader.Length > 64) return false;
        if (!IsPlausibleId(idHeader) || !AllowedExtensionIds.Contains(idHeader)) return false;
        id = idHeader;
        return true;
    }

    /// <summary>
    /// True only if the Origin header is exactly "chrome-extension://&lt;id&gt;" (or "moz-extension://&lt;uuid&gt;")
    /// and that id is in the allowlist. Web pages (https://..., http://localhost..., "null"), a missing header,
    /// a trailing slash, upper case, or any other shape are all refused.
    /// </summary>
    /// <param name="origin">The same text back, to be used in the CORS header. Empty when not allowed.</param>
    public bool TryGetAllowedOrigin(string? originHeader, out string origin)
    {
        origin = "";
        if (string.IsNullOrEmpty(originHeader) || originHeader.Length > 128) return false;

        string id;
        if (originHeader.StartsWith(ChromeScheme, StringComparison.Ordinal))
        {
            id = originHeader[ChromeScheme.Length..];
            if (!ChromeIdShape().IsMatch(id)) return false;
        }
        else if (originHeader.StartsWith(FirefoxScheme, StringComparison.Ordinal))
        {
            id = originHeader[FirefoxScheme.Length..];
            if (!FirefoxIdShape().IsMatch(id)) return false;
        }
        else
        {
            return false;
        }

        if (!AllowedExtensionIds.Contains(id)) return false;
        origin = originHeader;
        return true;
    }
}

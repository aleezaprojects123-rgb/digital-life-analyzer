using System.Text.RegularExpressions;
using Dla.Agent.Activity.Model;
using Dla.Agent.Activity.Ocr;
using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Activity.Classification;

/// <summary>
/// Rule-based, in-memory classifier mapping foreground process names, transient OCR text,
/// and active media state into the nine Contract 4 activity categories.
/// Never stores, logs, or returns raw OCR text.
/// </summary>
public sealed class ActivityClassifier : IActivityClassifier
{
    private static readonly IReadOnlyDictionary<string, ActivityCategory> DedicatedAppRules =
        new Dictionary<string, ActivityCategory>(StringComparer.OrdinalIgnoreCase)
        {
            // Education
            ["anki"] = ActivityCategory.Education,
            ["zotero"] = ActivityCategory.Education,
            ["mendeley"] = ActivityCategory.Education,
            ["geogebra"] = ActivityCategory.Education,
            ["matlab"] = ActivityCategory.Education,
            ["wolfram"] = ActivityCategory.Education,
            ["mathematica"] = ActivityCategory.Education,
            ["scratch"] = ActivityCategory.Education,
            ["quizlet"] = ActivityCategory.Education,
            ["duolingo"] = ActivityCategory.Education,
            ["calibre"] = ActivityCategory.Education,
            ["rstudio"] = ActivityCategory.Education,

            // Work & Productivity
            ["code"] = ActivityCategory.WorkAndProductivity,
            ["devenv"] = ActivityCategory.WorkAndProductivity,
            ["rider64"] = ActivityCategory.WorkAndProductivity,
            ["rider"] = ActivityCategory.WorkAndProductivity,
            ["pycharm64"] = ActivityCategory.WorkAndProductivity,
            ["pycharm"] = ActivityCategory.WorkAndProductivity,
            ["idea64"] = ActivityCategory.WorkAndProductivity,
            ["webstorm64"] = ActivityCategory.WorkAndProductivity,
            ["webstorm"] = ActivityCategory.WorkAndProductivity,
            ["clion64"] = ActivityCategory.WorkAndProductivity,
            ["goland64"] = ActivityCategory.WorkAndProductivity,
            ["sublime_text"] = ActivityCategory.WorkAndProductivity,
            ["notepad++"] = ActivityCategory.WorkAndProductivity,
            ["windowsterminal"] = ActivityCategory.WorkAndProductivity,
            ["wt"] = ActivityCategory.WorkAndProductivity,
            ["powershell"] = ActivityCategory.WorkAndProductivity,
            ["pwsh"] = ActivityCategory.WorkAndProductivity,
            ["cmd"] = ActivityCategory.WorkAndProductivity,
            ["docker"] = ActivityCategory.WorkAndProductivity,
            ["docker desktop"] = ActivityCategory.WorkAndProductivity,
            ["postman"] = ActivityCategory.WorkAndProductivity,
            ["insomnia"] = ActivityCategory.WorkAndProductivity,
            ["figma"] = ActivityCategory.WorkAndProductivity,
            ["winword"] = ActivityCategory.WorkAndProductivity,
            ["excel"] = ActivityCategory.WorkAndProductivity,
            ["powerpnt"] = ActivityCategory.WorkAndProductivity,
            ["onenote"] = ActivityCategory.WorkAndProductivity,
            ["notion"] = ActivityCategory.WorkAndProductivity,
            ["obsidian"] = ActivityCategory.WorkAndProductivity,
            ["visio"] = ActivityCategory.WorkAndProductivity,
            ["winproj"] = ActivityCategory.WorkAndProductivity,
            ["cursor"] = ActivityCategory.WorkAndProductivity,
            ["windsurf"] = ActivityCategory.WorkAndProductivity,

            // Entertainment
            ["vlc"] = ActivityCategory.Entertainment,
            ["mpv"] = ActivityCategory.Entertainment,
            ["mpc-hc"] = ActivityCategory.Entertainment,
            ["mpc-hc64"] = ActivityCategory.Entertainment,
            ["wmplayer"] = ActivityCategory.Entertainment,
            ["spotify"] = ActivityCategory.Entertainment,
            ["itunes"] = ActivityCategory.Entertainment,
            ["applemusic"] = ActivityCategory.Entertainment,
            ["netflix"] = ActivityCategory.Entertainment,
            ["kodi"] = ActivityCategory.Entertainment,
            ["plex"] = ActivityCategory.Entertainment,
            ["stremio"] = ActivityCategory.Entertainment,

            // Social Media
            ["instagram"] = ActivityCategory.SocialMedia,
            ["tiktok"] = ActivityCategory.SocialMedia,
            ["facebook"] = ActivityCategory.SocialMedia,
            ["reddit"] = ActivityCategory.SocialMedia,
            ["snapchat"] = ActivityCategory.SocialMedia,
            ["pinterest"] = ActivityCategory.SocialMedia,

            // News & Information
            ["flipboard"] = ActivityCategory.NewsAndInformation,
            ["feedly"] = ActivityCategory.NewsAndInformation,

            // Communication
            ["ms-teams"] = ActivityCategory.Communication,
            ["teams"] = ActivityCategory.Communication,
            ["slack"] = ActivityCategory.Communication,
            ["discord"] = ActivityCategory.Communication,
            ["zoom"] = ActivityCategory.Communication,
            ["whatsapp"] = ActivityCategory.Communication,
            ["whatsapp.root"] = ActivityCategory.Communication,
            ["telegram"] = ActivityCategory.Communication,
            ["signal"] = ActivityCategory.Communication,
            ["skype"] = ActivityCategory.Communication,
            ["webex"] = ActivityCategory.Communication,
            ["outlook"] = ActivityCategory.Communication,
            ["olk"] = ActivityCategory.Communication,
            ["thunderbird"] = ActivityCategory.Communication,
            ["mailspring"] = ActivityCategory.Communication,

            // Gaming
            ["steam"] = ActivityCategory.Gaming,
            ["steamwebhelper"] = ActivityCategory.Gaming,
            ["epicgameslauncher"] = ActivityCategory.Gaming,
            ["riotclientservices"] = ActivityCategory.Gaming,
            ["riotclient"] = ActivityCategory.Gaming,
            ["valorant"] = ActivityCategory.Gaming,
            ["valorant-win64-shipping"] = ActivityCategory.Gaming,
            ["leagueoflegends"] = ActivityCategory.Gaming,
            ["minecraft"] = ActivityCategory.Gaming,
            ["minecraftlauncher"] = ActivityCategory.Gaming,
            ["robloxplayerbeta"] = ActivityCategory.Gaming,
            ["cs2"] = ActivityCategory.Gaming,
            ["dota2"] = ActivityCategory.Gaming,
            ["genshinimpact"] = ActivityCategory.Gaming,
            ["battle.net"] = ActivityCategory.Gaming,
            ["eadesktop"] = ActivityCategory.Gaming,
            ["playnite"] = ActivityCategory.Gaming,
        };

    private static readonly IReadOnlySet<string> MultiPurposeApps =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "iexplore",
            "explorer", "notepad", "msedgewebview2", "acrobat", "acrord32", "foxitpdfreader"
        };

    private sealed record KeywordRule(ActivityCategory Category, string Term, int Weight);

    private static readonly KeywordRule[] OcrKeywordRules =
    [
        // Education
        new(ActivityCategory.Education, "coursera", 3),
        new(ActivityCategory.Education, "khan academy", 3),
        new(ActivityCategory.Education, "edx", 2),
        new(ActivityCategory.Education, "udemy", 2),
        new(ActivityCategory.Education, "lecture", 2),
        new(ActivityCategory.Education, "syllabus", 2),
        new(ActivityCategory.Education, "assignment", 2),
        new(ActivityCategory.Education, "homework", 2),
        new(ActivityCategory.Education, "textbook", 2),
        new(ActivityCategory.Education, "flashcard", 2),
        new(ActivityCategory.Education, "university", 2),
        new(ActivityCategory.Education, "quiz", 1),
        new(ActivityCategory.Education, "exam", 1),
        new(ActivityCategory.Education, "tutorial", 1),
        new(ActivityCategory.Education, "course", 1),
        new(ActivityCategory.Education, "theorem", 2),
        new(ActivityCategory.Education, "study", 1),

        // Work & Productivity
        new(ActivityCategory.WorkAndProductivity, "pull request", 3),
        new(ActivityCategory.WorkAndProductivity, "build succeeded", 3),
        new(ActivityCategory.WorkAndProductivity, "visual studio", 3),
        new(ActivityCategory.WorkAndProductivity, "github", 2),
        new(ActivityCategory.WorkAndProductivity, "gitlab", 2),
        new(ActivityCategory.WorkAndProductivity, "jira", 2),
        new(ActivityCategory.WorkAndProductivity, "confluence", 2),
        new(ActivityCategory.WorkAndProductivity, "spreadsheet", 2),
        new(ActivityCategory.WorkAndProductivity, "invoice", 2),
        new(ActivityCategory.WorkAndProductivity, "kanban", 2),
        new(ActivityCategory.WorkAndProductivity, "sprint", 2),
        new(ActivityCategory.WorkAndProductivity, "commit", 1),
        new(ActivityCategory.WorkAndProductivity, "compile", 2),
        new(ActivityCategory.WorkAndProductivity, "documentation", 1),
        new(ActivityCategory.WorkAndProductivity, "api reference", 2),
        new(ActivityCategory.WorkAndProductivity, "stackoverflow", 2),
        new(ActivityCategory.WorkAndProductivity, "google docs", 2),
        new(ActivityCategory.WorkAndProductivity, "google sheets", 2),

        // Entertainment
        new(ActivityCategory.Entertainment, "youtube", 2),
        new(ActivityCategory.Entertainment, "netflix", 3),
        new(ActivityCategory.Entertainment, "prime video", 3),
        new(ActivityCategory.Entertainment, "disney+", 3),
        new(ActivityCategory.Entertainment, "spotify", 3),
        new(ActivityCategory.Entertainment, "twitch", 3),
        new(ActivityCategory.Entertainment, "now playing", 2),
        new(ActivityCategory.Entertainment, "episode", 2),
        new(ActivityCategory.Entertainment, "season", 1),
        new(ActivityCategory.Entertainment, "trailer", 2),
        new(ActivityCategory.Entertainment, "playlist", 2),
        new(ActivityCategory.Entertainment, "subscribe", 1),
        new(ActivityCategory.Entertainment, "movie", 1),

        // Social Media
        new(ActivityCategory.SocialMedia, "instagram", 3),
        new(ActivityCategory.SocialMedia, "tiktok", 3),
        new(ActivityCategory.SocialMedia, "facebook", 3),
        new(ActivityCategory.SocialMedia, "reddit", 3),
        new(ActivityCategory.SocialMedia, "linkedin", 2),
        new(ActivityCategory.SocialMedia, "snapchat", 3),
        new(ActivityCategory.SocialMedia, "followers", 2),
        new(ActivityCategory.SocialMedia, "following", 1),
        new(ActivityCategory.SocialMedia, "reels", 2),
        new(ActivityCategory.SocialMedia, "for you", 2),
        new(ActivityCategory.SocialMedia, "reposts", 2),
        new(ActivityCategory.SocialMedia, "upvote", 2),

        // News & Information
        new(ActivityCategory.NewsAndInformation, "breaking news", 3),
        new(ActivityCategory.NewsAndInformation, "wikipedia", 3),
        new(ActivityCategory.NewsAndInformation, "reuters", 3),
        new(ActivityCategory.NewsAndInformation, "bbc news", 3),
        new(ActivityCategory.NewsAndInformation, "the guardian", 3),
        new(ActivityCategory.NewsAndInformation, "nytimes", 3),
        new(ActivityCategory.NewsAndInformation, "headline", 2),
        new(ActivityCategory.NewsAndInformation, "editorial", 2),
        new(ActivityCategory.NewsAndInformation, "forecast", 1),
        new(ActivityCategory.NewsAndInformation, "encyclopedia", 2),
        new(ActivityCategory.NewsAndInformation, "journalist", 2),

        // Communication
        new(ActivityCategory.Communication, "direct message", 3),
        new(ActivityCategory.Communication, "join call", 3),
        new(ActivityCategory.Communication, "whatsapp", 3),
        new(ActivityCategory.Communication, "discord", 3),
        new(ActivityCategory.Communication, "slack", 3),
        new(ActivityCategory.Communication, "microsoft teams", 3),
        new(ActivityCategory.Communication, "gmail", 3),
        new(ActivityCategory.Communication, "inbox", 2),
        new(ActivityCategory.Communication, "unread", 2),
        new(ActivityCategory.Communication, "reply", 1),
        new(ActivityCategory.Communication, "meeting", 1),
        new(ActivityCategory.Communication, "compose", 1),

        // Gaming
        new(ActivityCategory.Gaming, "leaderboard", 3),
        new(ActivityCategory.Gaming, "matchmaking", 3),
        new(ActivityCategory.Gaming, "multiplayer", 2),
        new(ActivityCategory.Gaming, "achievement", 2),
        new(ActivityCategory.Gaming, "steam", 2),
        new(ActivityCategory.Gaming, "play now", 2),
        new(ActivityCategory.Gaming, "quest", 1),
        new(ActivityCategory.Gaming, "respawn", 3),
        new(ActivityCategory.Gaming, "inventory", 1),

        // Shopping
        new(ActivityCategory.Shopping, "add to cart", 3),
        new(ActivityCategory.Shopping, "checkout", 3),
        new(ActivityCategory.Shopping, "buy now", 3),
        new(ActivityCategory.Shopping, "order summary", 3),
        new(ActivityCategory.Shopping, "amazon", 3),
        new(ActivityCategory.Shopping, "daraz", 3),
        new(ActivityCategory.Shopping, "aliexpress", 3),
        new(ActivityCategory.Shopping, "ebay", 3),
        new(ActivityCategory.Shopping, "wishlist", 2),
        new(ActivityCategory.Shopping, "subtotal", 2),
        new(ActivityCategory.Shopping, "shipping", 2),
    ];

    private static readonly Regex[] CompiledWordRegexes = OcrKeywordRules
        .Select(r => new Regex($@"(?<!\w){Regex.Escape(r.Term)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled))
        .ToArray();

    /// <summary>
    /// Normalizes a process name to match Contract 4 (<c>^[a-z0-9._-]+$</c>), or returns null if invalid.
    /// </summary>
    public static string? SanitizeProcessName(string? processName)
    {
        var normalized = ExcludedAppPolicy.NormalizeProcessName(processName);
        if (string.IsNullOrWhiteSpace(normalized)) return null;
        var clean = Regex.Replace(normalized, @"[^a-z0-9._-]+", "-").Trim('-');
        return string.IsNullOrEmpty(clean) ? null : clean;
    }

    public ActivityClassificationResult Classify(string? processName, OcrResult? ocrResult, bool hasMedia)
    {
        var normalized = ExcludedAppPolicy.NormalizeProcessName(processName);
        var appCategory = ActivityCategory.OtherUnknown;
        var hasAppRule = !string.IsNullOrEmpty(normalized) && DedicatedAppRules.TryGetValue(normalized, out appCategory);
        var isMultiPurpose = !string.IsNullOrEmpty(normalized) && MultiPurposeApps.Contains(normalized);

        // Score transient OCR text in-memory only; never copy or persist raw text.
        var ocrScores = ScoreOcr(ocrResult);
        var rankedOcr = ocrScores
            .Where(kv => kv.Value > 0)
            .OrderByDescending(kv => kv.Value)
            .ToList();

        var hasOcrTop = rankedOcr.Count > 0;
        var topOcr = hasOcrTop ? rankedOcr[0] : default;
        var secondOcr = rankedOcr.Count > 1 ? rankedOcr[1] : default;

        // 1. Dedicated application rule exists
        if (hasAppRule)
        {
            if (hasOcrTop)
            {
                if (topOcr.Key == appCategory)
                {
                    return new ActivityClassificationResult(appCategory, EvidenceState.Strong, ActivityStatus.Classified, ActivityMethod.Rules);
                }

                // Strong competing OCR signal against a dedicated app indicates conflicting evidence
                if (topOcr.Value >= 3 && (!ocrScores.TryGetValue(appCategory, out var appOcrScore) || topOcr.Value >= appOcrScore + 2))
                {
                    return new ActivityClassificationResult(ActivityCategory.OtherUnknown, EvidenceState.Conflicting, ActivityStatus.Uncertain, ActivityMethod.Rules);
                }
            }

            if (appCategory == ActivityCategory.Entertainment && hasMedia)
            {
                return new ActivityClassificationResult(appCategory, EvidenceState.Strong, ActivityStatus.Classified, ActivityMethod.Rules);
            }

            return new ActivityClassificationResult(appCategory, EvidenceState.Moderate, ActivityStatus.Classified, ActivityMethod.Rules);
        }

        // 2. Multi-purpose / browser / unknown app: rely on OCR + media
        if (hasOcrTop)
        {
            // Conflicting OCR signals (close runner-up across distinct categories)
            if (rankedOcr.Count > 1 && secondOcr.Value >= 2 && secondOcr.Value >= topOcr.Value * 0.75)
            {
                return new ActivityClassificationResult(ActivityCategory.OtherUnknown, EvidenceState.Conflicting, ActivityStatus.Uncertain, ActivityMethod.Rules);
            }

            if (topOcr.Value >= 3)
            {
                return new ActivityClassificationResult(topOcr.Key, EvidenceState.Strong, ActivityStatus.Classified, ActivityMethod.Rules);
            }

            if (topOcr.Value == 2)
            {
                var status = isMultiPurpose ? ActivityStatus.Classified : ActivityStatus.Inferred;
                return new ActivityClassificationResult(topOcr.Key, EvidenceState.Moderate, status, ActivityMethod.Rules);
            }

            return new ActivityClassificationResult(topOcr.Key, EvidenceState.Weak, ActivityStatus.Inferred, ActivityMethod.Rules);
        }

        // 3. Media playback alone on a browser/unruled app hints at Entertainment
        if (hasMedia)
        {
            return new ActivityClassificationResult(ActivityCategory.Entertainment, EvidenceState.Weak, ActivityStatus.Inferred, ActivityMethod.Rules);
        }

        // 4. Missing evidence fallback
        return new ActivityClassificationResult(ActivityCategory.OtherUnknown, EvidenceState.Missing, ActivityStatus.Uncertain, ActivityMethod.Rules);
    }

    private static Dictionary<ActivityCategory, int> ScoreOcr(OcrResult? ocrResult)
    {
        var scores = new Dictionary<ActivityCategory, int>();
        if (ocrResult is null || ocrResult.IsDisposed || ocrResult.IsEmpty)
            return scores;

        var text = ocrResult.Text;
        for (var i = 0; i < OcrKeywordRules.Length; i++)
        {
            if (CompiledWordRegexes[i].IsMatch(text))
            {
                var rule = OcrKeywordRules[i];
                scores[rule.Category] = scores.GetValueOrDefault(rule.Category) + rule.Weight;
            }
        }
        return scores;
    }
}

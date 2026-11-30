namespace Dla.Agent.Activity.Model;

/// <summary>
/// The nine standardized functional activity categories (Contract 4).
/// </summary>
public enum ActivityCategory
{
    Education,
    WorkAndProductivity,
    Entertainment,
    SocialMedia,
    NewsAndInformation,
    Communication,
    Gaming,
    Shopping,
    OtherUnknown
}

public static class ActivityCategoryExtensions
{
    public const string Education = "Education";
    public const string WorkAndProductivity = "Work & Productivity";
    public const string Entertainment = "Entertainment";
    public const string SocialMedia = "Social Media";
    public const string NewsAndInformation = "News & Information";
    public const string Communication = "Communication";
    public const string Gaming = "Gaming";
    public const string Shopping = "Shopping";
    public const string OtherUnknown = "Other / Unknown";

    public static string ToContractString(this ActivityCategory category) => category switch
    {
        ActivityCategory.Education => Education,
        ActivityCategory.WorkAndProductivity => WorkAndProductivity,
        ActivityCategory.Entertainment => Entertainment,
        ActivityCategory.SocialMedia => SocialMedia,
        ActivityCategory.NewsAndInformation => NewsAndInformation,
        ActivityCategory.Communication => Communication,
        ActivityCategory.Gaming => Gaming,
        ActivityCategory.Shopping => Shopping,
        ActivityCategory.OtherUnknown => OtherUnknown,
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unknown activity category")
    };

    public static bool TryParseContract(string? value, out ActivityCategory category)
    {
        switch (value)
        {
            case Education:
                category = ActivityCategory.Education;
                return true;
            case WorkAndProductivity:
                category = ActivityCategory.WorkAndProductivity;
                return true;
            case Entertainment:
                category = ActivityCategory.Entertainment;
                return true;
            case SocialMedia:
                category = ActivityCategory.SocialMedia;
                return true;
            case NewsAndInformation:
                category = ActivityCategory.NewsAndInformation;
                return true;
            case Communication:
                category = ActivityCategory.Communication;
                return true;
            case Gaming:
                category = ActivityCategory.Gaming;
                return true;
            case Shopping:
                category = ActivityCategory.Shopping;
                return true;
            case OtherUnknown:
                category = ActivityCategory.OtherUnknown;
                return true;
            default:
                category = ActivityCategory.OtherUnknown;
                return false;
        }
    }
}

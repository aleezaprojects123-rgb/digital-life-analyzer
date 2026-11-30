using System.Text.Json;

namespace Dla.Agent.Activity.Privacy;

/// <summary>
/// Manages user-controlled application exclusions saved in %LocalAppData%\DigitalLifeAnalyzer\excluded-apps.json.
///
///   { "excludedProcesses": [ "private-tool", "sensitive-app" ] }
///
/// Default is empty: no applications are excluded automatically.
/// Normalization is case-insensitive, strips paths and strips optional .exe extensions.
/// Unknown or unidentifiable process names fail closed (IsExcluded returns true).
/// </summary>
public sealed class ExcludedAppPolicy : IExcludedAppPolicy
{
    public const string FileName = "excluded-apps.json";
    private const int MaxFileBytes = 64 * 1024; // 64 KB limit for exclusion configuration

    private readonly string _dataDir;
    private readonly string _filePath;
    private readonly IAgentLog? _log;
    private readonly object _gate = new();
    private HashSet<string> _excludedProcesses = new(StringComparer.OrdinalIgnoreCase);

    public ExcludedAppPolicy(string dataDir, IAgentLog? log = null)
    {
        _dataDir = dataDir;
        _filePath = Path.Combine(dataDir, FileName);
        _log = log;
        Load();
    }

    /// <summary>
    /// Normalizes a process name or executable path to a canonical lowercase name without .exe extension.
    /// E.g. "C:\Program Files\App\MyApp.EXE" -> "myapp"
    /// </summary>
    public static string NormalizeProcessName(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        var name = Path.GetFileName(input.Trim()).ToLowerInvariant();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        return name;
    }

    public bool IsExcluded(string? processName)
    {
        // Fail closed on unknown or invalid process identity
        if (string.IsNullOrWhiteSpace(processName)) return true;

        var normalized = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized)) return true;

        lock (_gate)
        {
            return _excludedProcesses.Contains(normalized);
        }
    }

    public IReadOnlySet<string> GetExcludedProcesses()
    {
        lock (_gate)
        {
            return new HashSet<string>(_excludedProcesses, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void AddExcludedProcess(string processName)
    {
        var normalized = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized)) return;

        lock (_gate)
        {
            if (_excludedProcesses.Add(normalized))
            {
                Save();
            }
        }
    }

    public void RemoveExcludedProcess(string processName)
    {
        var normalized = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized)) return;

        lock (_gate)
        {
            if (_excludedProcesses.Remove(normalized))
            {
                Save();
            }
        }
    }

    public void SetExcludedProcesses(IEnumerable<string> processNames)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in processNames)
        {
            var normalized = NormalizeProcessName(p);
            if (!string.IsNullOrEmpty(normalized)) set.Add(normalized);
        }

        lock (_gate)
        {
            _excludedProcesses = set;
            Save();
        }
    }

    private void Load()
    {
        lock (_gate)
        {
            _excludedProcesses.Clear();
            try
            {
                var info = new FileInfo(_filePath);
                if (!info.Exists || info.Length == 0 || info.Length > MaxFileBytes) return;

                using var doc = JsonDocument.Parse(File.ReadAllBytes(_filePath));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;

                if (!root.TryGetProperty("excludedProcesses", out var arr) || arr.ValueKind != JsonValueKind.Array)
                    return;

                foreach (var elem in arr.EnumerateArray())
                {
                    if (elem.ValueKind == JsonValueKind.String)
                    {
                        var norm = NormalizeProcessName(elem.GetString());
                        if (!string.IsNullOrEmpty(norm)) _excludedProcesses.Add(norm);
                    }
                }
            }
            catch (Exception ex)
            {
                _log?.Write($"Failed to load excluded applications configuration ({ex.GetType().Name}). Retaining empty policy.");
            }
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(_dataDir);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteStartArray("excludedProcesses");
                foreach (var item in _excludedProcesses)
                {
                    writer.WriteStringValue(item);
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            var tempPath = _filePath + ".tmp";
            File.WriteAllBytes(tempPath, stream.ToArray());
            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _log?.Write($"Failed to save excluded applications configuration ({ex.GetType().Name}).");
        }
    }
}

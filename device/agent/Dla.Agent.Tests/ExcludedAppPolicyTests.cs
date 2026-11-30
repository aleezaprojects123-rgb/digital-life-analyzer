using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Tests;

/// <summary>
/// Unit tests for ExcludedAppPolicy.
/// Each test uses its own temp directory; no shared state.
/// </summary>
public class ExcludedAppPolicyTests : IDisposable
{
    private readonly string _dir;

    public ExcludedAppPolicyTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "dla-excl-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private ExcludedAppPolicy Make() => new(_dir);

    // ── Default state ─────────────────────────────────────────────────────────

    [Fact]
    public void Default_exclusion_list_is_empty()
    {
        var policy = Make();
        Assert.Empty(policy.GetExcludedProcesses());
    }

    [Fact]
    public void Unknown_process_is_not_excluded_by_default()
    {
        var policy = Make();
        Assert.False(policy.IsExcluded("notepad"));
    }

    // ── Fail-closed on null/empty ─────────────────────────────────────────────

    [Fact]
    public void Null_process_name_fails_closed()
    {
        var policy = Make();
        Assert.True(policy.IsExcluded(null));
    }

    [Fact]
    public void Empty_process_name_fails_closed()
    {
        var policy = Make();
        Assert.True(policy.IsExcluded(string.Empty));
    }

    [Fact]
    public void Whitespace_process_name_fails_closed()
    {
        var policy = Make();
        Assert.True(policy.IsExcluded("   "));
    }

    // ── Normalization ──────────────────────────────────────────────────────────

    [Fact]
    public void Normalization_strips_exe_extension()
    {
        Assert.Equal("notepad", ExcludedAppPolicy.NormalizeProcessName("notepad.exe"));
    }

    [Fact]
    public void Normalization_strips_path()
    {
        Assert.Equal("myapp", ExcludedAppPolicy.NormalizeProcessName(@"C:\Program Files\App\MyApp.EXE"));
    }

    [Fact]
    public void Normalization_lowercases()
    {
        Assert.Equal("notepad", ExcludedAppPolicy.NormalizeProcessName("NOTEPAD"));
    }

    [Fact]
    public void Normalization_null_returns_empty()
    {
        Assert.Equal(string.Empty, ExcludedAppPolicy.NormalizeProcessName(null));
    }

    // ── Case insensitivity ────────────────────────────────────────────────────

    [Fact]
    public void Exclusion_is_case_insensitive()
    {
        var policy = Make();
        policy.AddExcludedProcess("notepad");
        Assert.True(policy.IsExcluded("NOTEPAD"));
        Assert.True(policy.IsExcluded("NOTEPAD.EXE"));
        Assert.True(policy.IsExcluded("Notepad.exe"));
    }

    // ── Add / Remove / Set ────────────────────────────────────────────────────

    [Fact]
    public void AddExcludedProcess_excludes_process()
    {
        var policy = Make();
        policy.AddExcludedProcess("private-tool");
        Assert.True(policy.IsExcluded("private-tool"));
    }

    [Fact]
    public void RemoveExcludedProcess_unexcludes_process()
    {
        var policy = Make();
        policy.AddExcludedProcess("private-tool");
        policy.RemoveExcludedProcess("private-tool");
        Assert.False(policy.IsExcluded("private-tool"));
    }

    [Fact]
    public void SetExcludedProcesses_replaces_all()
    {
        var policy = Make();
        policy.AddExcludedProcess("old-app");
        policy.SetExcludedProcesses(["app-a", "app-b"]);
        Assert.False(policy.IsExcluded("old-app"));
        Assert.True(policy.IsExcluded("app-a"));
        Assert.True(policy.IsExcluded("app-b"));
    }

    // ── Persistence ───────────────────────────────────────────────────────────

    [Fact]
    public void Exclusions_are_persisted_across_instances()
    {
        var policy1 = Make();
        policy1.AddExcludedProcess("my-secret-app");

        var policy2 = Make(); // new instance reading same directory
        Assert.True(policy2.IsExcluded("my-secret-app"));
    }

    // ── Malformed JSON ────────────────────────────────────────────────────────

    [Fact]
    public void Malformed_json_produces_empty_safe_policy()
    {
        File.WriteAllText(Path.Combine(_dir, ExcludedAppPolicy.FileName), "{ not valid json }}}");
        var policy = Make();
        Assert.Empty(policy.GetExcludedProcesses());
        // Does not throw, does not exclude unknown process
        Assert.False(policy.IsExcluded("notepad"));
    }

    // ── Max file size ─────────────────────────────────────────────────────────

    [Fact]
    public void File_exceeding_max_size_produces_empty_policy()
    {
        // Write a 65 KB+ file (MaxFileBytes is 64 KB = 65,536 bytes)
        var bigJson = "{\"excludedProcesses\":[" + string.Join(",", Enumerable.Range(0, 5000).Select(i => $"\"application-name-{i}\"")) + "]}";
        File.WriteAllText(Path.Combine(_dir, ExcludedAppPolicy.FileName), bigJson);
        var policy = Make();
        Assert.Empty(policy.GetExcludedProcesses());
    }
}

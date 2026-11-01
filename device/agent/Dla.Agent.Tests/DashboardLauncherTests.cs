using System.Diagnostics;
using System.Windows.Forms;
using Dla.Agent.Dashboard;
using Dla.Agent.Link;
using Dla.Agent.Tray;

namespace Dla.Agent.Tests;

/// <summary>Records the addresses it was asked to open. A test never starts a real browser: only this fake and a recording starter are used.</summary>
internal sealed class FakeBrowserLauncher : IBrowserLauncher
{
    public List<string> Opened { get; } = [];
    public Exception? Throws { get; set; }

    public void Open(string url)
    {
        if (Throws is not null) throw Throws;
        Opened.Add(url);
    }
}

/// <summary>A dashboard whose answer a test chooses, and that counts how often it was asked to open.</summary>
internal sealed class FakeDashboard : IDashboard
{
    public DashboardAvailability Availability { get; set; } = DashboardAvailability.Ready;
    public bool CheckThrows { get; set; }
    public Exception? OpenThrows { get; set; }
    public int OpenCalls, CheckCalls;

    public DashboardAvailability Check()
    {
        CheckCalls++;
        if (CheckThrows) throw new InvalidOperationException("boom");
        return Availability;
    }

    public bool Open()
    {
        OpenCalls++;
        if (OpenThrows is not null) throw OpenThrows;
        return true;
    }
}

public class DashboardAddressTests
{
    [Fact]
    public void The_address_is_the_loopback_host_with_the_port_and_nothing_else()
    {
        Assert.Equal("http://127.0.0.1:49721/", AgentLinkConfig.DashboardAddress(49721));
        Assert.Equal("http://127.0.0.1:1/", AgentLinkConfig.DashboardAddress(1));
        Assert.Equal("http://127.0.0.1:65535/", AgentLinkConfig.DashboardAddress(65535));
    }

    [Fact]
    public void The_address_for_the_agents_own_port_constant_uses_that_constant_not_a_copy_of_the_number()
    {
        Assert.Equal($"http://{AgentLinkConfig.LoopbackHost}:{AgentLinkConfig.DefaultPort}/", AgentLinkConfig.DashboardAddress(AgentLinkConfig.DefaultPort));
        Assert.Equal("127.0.0.1", AgentLinkConfig.LoopbackHost);
    }

    [Fact]
    public void The_address_has_no_path_query_fragment_or_user_part()
    {
        var uri = new Uri(AgentLinkConfig.DashboardAddress(AgentLinkConfig.DefaultPort));
        Assert.Equal("http", uri.Scheme);
        Assert.Equal("127.0.0.1", uri.Host);
        Assert.Equal("/", uri.AbsolutePath);
        Assert.Equal("", uri.Query);
        Assert.Equal("", uri.Fragment);
        Assert.Equal("", uri.UserInfo);
    }

    [Fact]
    public void The_address_is_what_the_launcher_accepts()
    {
        Assert.True(BrowserLauncher.IsDashboardAddress(AgentLinkConfig.DashboardAddress(AgentLinkConfig.DefaultPort)));
    }
}

public class BrowserLauncherTests
{
    [Theory]
    [InlineData("http://127.0.0.1:49721/")]
    [InlineData("http://127.0.0.1:1/")]
    [InlineData("http://127.0.0.1:80/")]
    [InlineData("http://127.0.0.1:65535/")]
    public void Only_the_dashboards_own_address_is_accepted(string url)
    {
        Assert.True(BrowserLauncher.IsDashboardAddress(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("https://127.0.0.1:49721/")]                     // not http
    [InlineData("HTTP://127.0.0.1:49721/")]                      // not exactly the address the agent builds
    [InlineData("http://localhost:49721/")]                      // the agent's Host check refuses this name
    [InlineData("http://127.0.0.2:49721/")]
    [InlineData("http://0.0.0.0:49721/")]
    [InlineData("http://[::1]:49721/")]
    [InlineData("http://evil.example:49721/")]
    [InlineData("http://127.0.0.1.evil.example:49721/")]
    [InlineData("http://127.0.0.1:49721")]                       // no closing slash
    [InlineData("http://127.0.0.1:49721//")]
    [InlineData("http://127.0.0.1:49721/x")]                     // a path
    [InlineData("http://127.0.0.1:49721/?a=1")]                  // a query
    [InlineData("http://127.0.0.1:49721/#top")]                  // a fragment
    [InlineData("http://user@127.0.0.1:49721/")]                 // user part
    [InlineData("http://127.0.0.1:49721/ --kiosk")]              // something after it
    [InlineData(" http://127.0.0.1:49721/")]
    [InlineData("http://127.0.0.1:49721/ ")]
    [InlineData("http://127.0.0.1:0/")]
    [InlineData("http://127.0.0.1:65536/")]
    [InlineData("http://127.0.0.1:99999/")]
    [InlineData("http://127.0.0.1:123456/")]
    [InlineData("http://127.0.0.1:049721/")]                     // leading zero (and too long)
    [InlineData("http://127.0.0.1:08080/")]                      // leading zero, 5 digits: only the leading-zero rule refuses this
    [InlineData("http://127.0.0.1:0080/")]
    [InlineData("http://127.0.0.1:00001/")]
    [InlineData("http://127.0.0.1:00/")]
    [InlineData("http://127.0.0.1:+49721/")]
    [InlineData("http://127.0.0.1:-1/")]
    [InlineData("http://127.0.0.1:4972a/")]
    [InlineData("http://127.0.0.1:/")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("calc.exe")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData(@"\\server\share\x.exe")]
    public void Anything_else_is_refused(string? url)
    {
        Assert.False(BrowserLauncher.IsDashboardAddress(url));
    }

    [Fact]
    public void Opening_hands_the_address_to_windows_as_the_file_to_open_with_no_arguments()
    {
        ProcessStartInfo? seen = null;
        var launcher = new BrowserLauncher(info => seen = info);

        launcher.Open("http://127.0.0.1:49721/");

        Assert.NotNull(seen);
        Assert.Equal("http://127.0.0.1:49721/", seen!.FileName);
        Assert.True(seen.UseShellExecute);                       // the default browser opens the address
        Assert.Equal("", seen.Arguments);
        Assert.Empty(seen.ArgumentList);
        Assert.Equal("", seen.Verb);                             // no special verb such as runas
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("calc.exe")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData("http://127.0.0.1:49721/x")]
    [InlineData("")]
    public void A_wrong_address_throws_and_nothing_is_started(string url)
    {
        var started = 0;
        var launcher = new BrowserLauncher(_ => started++);

        Assert.Throws<ArgumentException>(() => launcher.Open(url));
        Assert.Equal(0, started);
    }
}

public class LocalDashboardTests
{
    private static readonly int Port = AgentLinkConfig.DefaultPort;

    private sealed class Rig : IDisposable
    {
        public TempData Data = new();
        public string Ui => Path.Combine(Data.Root, "ui");
        public bool LinkUp = true;
        public FakeBrowserLauncher Launcher = new();
        public FakeLog Log = new();
        public LocalDashboard Dashboard;

        public Rig(int? port = null, string? uiFolder = null) =>
            Dashboard = new LocalDashboard(() => LinkUp, uiFolder ?? Ui, port ?? Port, Launcher, Log);

        public void WriteIndex()
        {
            Directory.CreateDirectory(Ui);
            File.WriteAllText(Path.Combine(Ui, "index.html"), "<!doctype html><title>test</title>");
        }

        public void Dispose() => Data.Dispose();
    }

    [Fact]
    public void Ready_when_the_link_is_up_and_the_index_file_is_there()
    {
        using var rig = new Rig();
        rig.WriteIndex();
        Assert.Equal(DashboardAvailability.Ready, rig.Dashboard.Check());
    }

    [Fact]
    public void Files_missing_when_the_ui_folder_does_not_exist()
    {
        using var rig = new Rig();
        Assert.False(Directory.Exists(rig.Ui));
        Assert.Equal(DashboardAvailability.FilesMissing, rig.Dashboard.Check());
    }

    [Fact]
    public void Files_missing_when_the_folder_is_there_but_index_html_is_not()
    {
        using var rig = new Rig();
        Directory.CreateDirectory(rig.Ui);
        File.WriteAllText(Path.Combine(rig.Ui, "other.html"), "x");
        Assert.Equal(DashboardAvailability.FilesMissing, rig.Dashboard.Check());
    }

    [Fact]
    public void Files_missing_when_index_html_is_a_folder_or_ui_is_a_file()
    {
        using var rig = new Rig();
        Directory.CreateDirectory(Path.Combine(rig.Ui, "index.html"));
        Assert.Equal(DashboardAvailability.FilesMissing, rig.Dashboard.Check());

        using var other = new Rig();
        File.WriteAllText(other.Ui, "a file where the folder should be");
        Assert.Equal(DashboardAvailability.FilesMissing, other.Dashboard.Check());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ui")]                           // relative: it would be looked for in whatever the current folder is
    [InlineData(@"..\ui")]
    public void Files_missing_for_an_empty_or_relative_folder_instead_of_guessing_from_the_current_folder(string folder)
    {
        using var rig = new Rig(uiFolder: folder);
        Assert.Equal(DashboardAvailability.FilesMissing, rig.Dashboard.Check());
    }

    [Fact]
    public void A_relative_folder_that_really_holds_the_files_is_still_not_trusted()
    {
        // The relative path below points at a real ui folder with a real index.html, as seen from the current folder. A check that
        // simply used it would say Ready. The dashboard must refuse it, because "relative" depends on where the program was started.
        using var rig = new Rig();
        rig.WriteIndex();
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), rig.Ui);
        if (Path.IsPathRooted(relative)) return;                                // another drive: there is no relative form, nothing to test
        Assert.True(File.Exists(Path.Combine(relative, "index.html")), "the premise: the relative path does find the file");

        var dashboard = new LocalDashboard(() => true, relative, Port, rig.Launcher, rig.Log);

        Assert.Equal(DashboardAvailability.FilesMissing, dashboard.Check());
        Assert.False(dashboard.Open());
        Assert.Empty(rig.Launcher.Opened);
    }

    [Fact]
    public void Files_missing_for_a_path_windows_can_not_use_and_nothing_throws()
    {
        using var rig = new Rig(uiFolder: Path.Combine(Path.GetTempPath(), "bad\0folder"));
        Assert.Equal(DashboardAvailability.FilesMissing, rig.Dashboard.Check());
    }

    [Fact]
    public void Not_running_when_the_link_is_down_even_if_the_files_are_there()
    {
        using var rig = new Rig();
        rig.WriteIndex();
        rig.LinkUp = false;
        Assert.Equal(DashboardAvailability.LinkNotRunning, rig.Dashboard.Check());
    }

    [Fact]
    public void Not_running_comes_first_when_both_the_link_and_the_files_are_missing()
    {
        using var rig = new Rig();
        rig.LinkUp = false;
        Assert.Equal(DashboardAvailability.LinkNotRunning, rig.Dashboard.Check());
    }

    [Fact]
    public void A_failing_link_check_counts_as_not_running_and_does_not_throw()
    {
        using var data = new TempData();
        var dashboard = new LocalDashboard(() => throw new InvalidOperationException("boom"), Path.Combine(data.Root, "ui"), Port, new FakeBrowserLauncher());
        Assert.Equal(DashboardAvailability.LinkNotRunning, dashboard.Check());
        Assert.False(dashboard.Open());
    }

    [Fact]
    public void The_answer_follows_the_files_and_the_link_each_time()
    {
        using var rig = new Rig();
        Assert.Equal(DashboardAvailability.FilesMissing, rig.Dashboard.Check());
        rig.WriteIndex();                                                       // the ui folder is copied in later
        Assert.Equal(DashboardAvailability.Ready, rig.Dashboard.Check());
        rig.LinkUp = false;
        Assert.Equal(DashboardAvailability.LinkNotRunning, rig.Dashboard.Check());
        rig.LinkUp = true;
        File.Delete(Path.Combine(rig.Ui, "index.html"));
        Assert.Equal(DashboardAvailability.FilesMissing, rig.Dashboard.Check());
    }

    [Fact]
    public void Opening_when_ready_asks_the_browser_for_the_address_built_from_the_port_constant_once()
    {
        using var rig = new Rig();
        rig.WriteIndex();

        Assert.True(rig.Dashboard.Open());

        Assert.Equal([$"http://127.0.0.1:{AgentLinkConfig.DefaultPort}/"], rig.Launcher.Opened);
        Assert.Equal([AgentLinkConfig.DashboardAddress(AgentLinkConfig.DefaultPort)], rig.Launcher.Opened);
        Assert.Empty(rig.Log.Lines);
    }

    [Fact]
    public void The_address_follows_the_port_it_was_given_it_is_not_fixed_in_the_class()
    {
        using var rig = new Rig(port: 50123);
        rig.WriteIndex();
        Assert.True(rig.Dashboard.Open());
        Assert.Equal(["http://127.0.0.1:50123/"], rig.Launcher.Opened);
    }

    [Fact]
    public void Opening_when_the_files_are_missing_or_the_link_is_down_starts_nothing()
    {
        using var rig = new Rig();
        Assert.False(rig.Dashboard.Open());                                     // files missing
        rig.WriteIndex();
        rig.LinkUp = false;
        Assert.False(rig.Dashboard.Open());                                     // link down
        Assert.Empty(rig.Launcher.Opened);
    }

    [Fact]
    public void Opening_looks_again_at_that_moment_so_a_link_that_just_went_down_is_not_opened()
    {
        using var rig = new Rig();
        rig.WriteIndex();
        Assert.Equal(DashboardAvailability.Ready, rig.Dashboard.Check());
        rig.LinkUp = false;                                                     // between the check and the click
        Assert.False(rig.Dashboard.Open());
        Assert.Empty(rig.Launcher.Opened);
    }

    [Fact]
    public void A_browser_that_can_not_be_started_gives_false_one_log_line_and_no_exception()
    {
        using var rig = new Rig();
        rig.WriteIndex();
        rig.Launcher.Throws = new System.ComponentModel.Win32Exception("no default browser, C:\\secret\\place");

        Assert.False(rig.Dashboard.Open());

        var line = Assert.Single(rig.Log.Lines);
        Assert.Contains("Win32Exception", line);                                // the kind of error only
        Assert.DoesNotContain("secret", line);                                  // never the message or a path
        Assert.DoesNotContain(rig.Ui, line);
        Assert.DoesNotContain("127.0.0.1", line);
    }

    [Fact]
    public void A_bad_port_is_refused_by_the_launcher_check_and_logged_not_thrown()
    {
        using var data = new TempData();
        Directory.CreateDirectory(Path.Combine(data.Root, "ui"));
        File.WriteAllText(Path.Combine(data.Root, "ui", "index.html"), "x");
        var log = new FakeLog();
        var dashboard = new LocalDashboard(() => true, Path.Combine(data.Root, "ui"), 0, new BrowserLauncher(_ => throw new InvalidOperationException("must not start")), log);

        Assert.False(dashboard.Open());
        Assert.Single(log.Lines);
    }

    [Fact]
    public void The_default_ui_folder_is_named_ui_and_sits_next_to_the_program()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "ui"), LocalDashboard.DefaultUiFolder());
        Assert.Equal("ui", LocalDashboard.UiFolderName);
        Assert.Equal("index.html", LocalDashboard.IndexFileName);
    }
}

/// <summary>The tray's dashboard item, with a fake dashboard and a fake icon: no real icon, no real files, no browser.</summary>
public class TrayDashboardItemTests
{
    private static ToolStripMenuItem Dash(TrayController tray) => (ToolStripMenuItem)tray.Menu.Items[1];

    [Fact]
    public void Ready_shows_the_plain_label_and_is_enabled()
    {
        using var tray = new TrayController(new AgentState(), new FakeDashboard { Availability = DashboardAvailability.Ready });
        Assert.Equal("Open dashboard", Dash(tray).Text);
        Assert.Equal(TrayController.DashboardLabel, Dash(tray).Text);
        Assert.True(Dash(tray).Enabled);
    }

    [Fact]
    public void Missing_files_say_so_and_the_item_is_greyed_out()
    {
        using var tray = new TrayController(new AgentState(), new FakeDashboard { Availability = DashboardAvailability.FilesMissing });
        Assert.Equal("Open dashboard (files not found)", Dash(tray).Text);
        Assert.Equal(TrayController.DashboardMissingLabel, Dash(tray).Text);
        Assert.False(Dash(tray).Enabled);
    }

    [Fact]
    public void A_link_that_is_not_up_says_not_running_and_the_item_is_greyed_out()
    {
        using var tray = new TrayController(new AgentState(), new FakeDashboard { Availability = DashboardAvailability.LinkNotRunning });
        Assert.Equal("Open dashboard (not running)", Dash(tray).Text);
        Assert.Equal(TrayController.DashboardNotRunningLabel, Dash(tray).Text);
        Assert.False(Dash(tray).Enabled);
    }

    [Fact]
    public void The_menu_keeps_its_three_items_in_order_with_quit_last()
    {
        using var tray = new TrayController(new AgentState(), new FakeDashboard());
        Assert.Equal(["Tracking: ON", "Open dashboard", "Quit"], tray.Menu.Items.Cast<ToolStripItem>().Select(i => i.Text));
        var quits = 0;
        tray.QuitRequested += (_, _) => quits++;
        ((ToolStripMenuItem)tray.Menu.Items[2]).PerformClick();
        Assert.Equal(1, quits);
    }

    [Fact]
    public void The_item_follows_the_dashboard_when_the_menu_is_opened_again()
    {
        var dashboard = new FakeDashboard { Availability = DashboardAvailability.FilesMissing };
        using var tray = new TrayController(new AgentState(), dashboard);
        Assert.False(Dash(tray).Enabled);

        dashboard.Availability = DashboardAvailability.Ready;                   // the ui folder was copied in
        tray.RefreshDashboardItem();                                            // what the menu's Opening event does
        Assert.Equal("Open dashboard", Dash(tray).Text);
        Assert.True(Dash(tray).Enabled);

        dashboard.Availability = DashboardAvailability.LinkNotRunning;
        tray.RefreshDashboardItem();
        Assert.Equal("Open dashboard (not running)", Dash(tray).Text);
        Assert.False(Dash(tray).Enabled);
    }

    [Fact]
    public void Opening_the_context_menu_refreshes_the_item()
    {
        var dashboard = new FakeDashboard { Availability = DashboardAvailability.FilesMissing };
        using var tray = new TrayController(new AgentState(), dashboard);
        var before = dashboard.CheckCalls;

        dashboard.Availability = DashboardAvailability.Ready;
        var opening = typeof(ToolStripDropDown).GetMethod("OnOpening", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        opening.Invoke(tray.Menu, [new System.ComponentModel.CancelEventArgs()]);

        Assert.True(dashboard.CheckCalls > before);
        Assert.Equal("Open dashboard", Dash(tray).Text);
    }

    [Fact]
    public void Clicking_a_ready_item_opens_the_dashboard_exactly_once()
    {
        var dashboard = new FakeDashboard();
        using var tray = new TrayController(new AgentState(), dashboard);
        Assert.Equal(0, dashboard.OpenCalls);                                   // building the tray opens nothing

        Dash(tray).PerformClick();

        Assert.Equal(1, dashboard.OpenCalls);
    }

    [Theory]
    [InlineData(DashboardAvailability.FilesMissing)]
    [InlineData(DashboardAvailability.LinkNotRunning)]
    public void Clicking_a_greyed_out_item_opens_nothing(DashboardAvailability availability)
    {
        var dashboard = new FakeDashboard { Availability = availability };
        using var tray = new TrayController(new AgentState(), dashboard);

        Dash(tray).PerformClick();

        Assert.Equal(0, dashboard.OpenCalls);
    }

    [Fact]
    public void A_click_on_an_item_that_has_become_stale_looks_again_and_opens_nothing()
    {
        var dashboard = new FakeDashboard();
        using var tray = new TrayController(new AgentState(), dashboard);
        Assert.True(Dash(tray).Enabled);                                        // the menu was opened while it was ready ...

        dashboard.Availability = DashboardAvailability.LinkNotRunning;          // ... and the link stopped before the click
        Dash(tray).PerformClick();

        Assert.Equal(0, dashboard.OpenCalls);
        Assert.False(Dash(tray).Enabled);                                       // and the item now says so
        Assert.Equal("Open dashboard (not running)", Dash(tray).Text);
    }

    [Fact]
    public void A_dashboard_that_throws_never_breaks_the_menu_or_the_agent()
    {
        var dashboard = new FakeDashboard { OpenThrows = new InvalidOperationException("boom") };
        using var tray = new TrayController(new AgentState(), dashboard);
        var quits = 0;
        tray.QuitRequested += (_, _) => quits++;

        var ex = Record.Exception(() => Dash(tray).PerformClick());
        Assert.Null(ex);
        Assert.Equal(1, dashboard.OpenCalls);

        ((ToolStripMenuItem)tray.Menu.Items[2]).PerformClick();                 // the tray still works
        Assert.Equal(1, quits);

        dashboard.CheckThrows = true;
        Assert.Null(Record.Exception(() => tray.RefreshDashboardItem()));
        Assert.Equal("Open dashboard (not running)", Dash(tray).Text);          // a failing check counts as "not running"
    }

    [Fact]
    public void The_dashboard_item_does_not_touch_the_tracking_state_or_the_pause_toggle()
    {
        var state = new AgentState();
        using var tray = new TrayController(state, new FakeDashboard());

        Dash(tray).PerformClick();

        Assert.True(state.TrackingEnabled);
        Assert.Equal("Tracking: ON", tray.Menu.Items[0].Text);
    }
}

/// <summary>Showing the (fake) icon uses the process-wide icon slot, so this runs with the other icon tests, one at a time.</summary>
[Collection("ProcessWide")]
public class TrayDashboardShowTests
{
    [Fact]
    public void Showing_the_icon_opens_nothing_the_dashboard_is_only_opened_by_a_click()
    {
        var dashboard = new FakeDashboard();
        var icons = new FakeIconFactory();
        using var tray = new TrayController(new AgentState(), icons.Create, dashboard);

        tray.Show();

        Assert.Single(icons.Made);
        Assert.Equal(0, dashboard.OpenCalls);                                   // the agent never opens a browser by itself
    }
}

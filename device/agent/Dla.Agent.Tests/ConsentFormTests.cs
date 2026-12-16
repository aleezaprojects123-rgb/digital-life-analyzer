using System.Windows.Forms;
using Dla.Agent.Consent;
using Dla.Agent.Ui;

namespace Dla.Agent.Tests;

/// <summary>Tests the consent window's logic without ever showing it on screen.</summary>
public class ConsentFormTests
{
    /// <summary>
    /// Raises the button's Click event directly. (Button.PerformClick does nothing on a window that was never shown,
    /// so it would make these tests pass for the wrong reason.) This ignores the Enabled state on purpose, which
    /// also proves the click handlers have their own guards.
    /// </summary>
    private static void Click(Button button) =>
        typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(button, [EventArgs.Empty]);

    [Fact]
    public void The_window_starts_with_the_box_unticked_accept_disabled_and_the_decision_declined()
    {
        using var form = new ConsentForm();

        Assert.False(form.AgreeBox.Checked);
        Assert.Equal("I have read and agree", form.AgreeBox.Text);
        Assert.False(form.AcceptControl.Enabled);
        Assert.True(form.DeclineControl.Enabled);
        Assert.Equal(ConsentDecision.Declined, form.Decision);
        Assert.Equal("Accept", form.AcceptControl.Text);
        Assert.Equal("Decline", form.DeclineControl.Text);
    }

    [Fact]
    public void Ticking_the_box_enables_accept_and_unticking_disables_it_again()
    {
        using var form = new ConsentForm();
        form.AgreeBox.Checked = true;
        Assert.True(form.AcceptControl.Enabled);
        form.AgreeBox.Checked = false;
        Assert.False(form.AcceptControl.Enabled);
    }

    [Fact]
    public void Pressing_accept_without_ticking_the_box_does_nothing()
    {
        using var form = new ConsentForm();
        Click(form.AcceptControl);                      // even a click that gets through is ignored without the tick
        Assert.Equal(ConsentDecision.Declined, form.Decision);
    }

    [Fact]
    public void Ticking_then_pressing_accept_gives_accepted()
    {
        using var form = new ConsentForm();
        form.AgreeBox.Checked = true;
        Click(form.AcceptControl);
        Assert.Equal(ConsentDecision.Accepted, form.Decision);
    }

    [Fact]
    public void Pressing_decline_gives_declined_even_after_ticking_the_box()
    {
        using var form = new ConsentForm();
        form.AgreeBox.Checked = true;
        Click(form.DeclineControl);
        Assert.Equal(ConsentDecision.Declined, form.Decision);
    }

    [Fact]
    public void Closing_the_window_without_choosing_counts_as_decline_even_with_the_box_ticked()
    {
        using var form = new ConsentForm();
        form.AgreeBox.Checked = true;                  // ticked but never pressed Accept
        form.Close();
        Assert.Equal(ConsentDecision.Declined, form.Decision);
    }

    [Fact]
    public void There_is_no_default_button_so_enter_can_never_accept_and_escape_declines()
    {
        using var form = new ConsentForm();
        Assert.Null(form.AcceptButton);
        Assert.Same(form.DeclineControl, form.CancelButton);
    }

    [Fact]
    public void The_terms_are_shown_read_only_and_scrollable()
    {
        using var form = new ConsentForm();
        Assert.True(form.TermsBox.ReadOnly);
        Assert.True(form.TermsBox.Multiline);
        Assert.Equal(ScrollBars.Vertical, form.TermsBox.ScrollBars);
        Assert.Equal(ConsentText.WindowTitle, form.Text);
        Assert.False(form.MaximizeBox);
    }
}

public class ConsentTextTests
{
    private static readonly string Body = ConsentText.Body;

    [Fact]
    public void The_version_is_a_constant_and_is_4_after_the_emailed_code_lock_was_added()
    {
        Assert.Equal(5, ConsentText.Version);
    }

    [Fact]
    public void The_text_says_stopping_website_recording_needs_an_emailed_code_and_stopping_everything_does_not()
    {
        Assert.Contains("the browser extension records websites by itself and the app takes screenshots", Body);
        Assert.Contains("each need a 6-digit code emailed to your account", Body);
        Assert.Contains("Signing out needs a code too.", Body);
        Assert.Contains("There is one switch for both. A Stop stops website recording and screenshots, and a Start starts both again.", Body);
        Assert.Contains("When the Digital Life Analyzer server cannot be reached, tracking cannot be stopped or started.", Body);
        Assert.Contains("The tray icon has no pause and no Quit. You can end the app without a code only in Task Manager or by uninstalling it.", Body);
        Assert.Contains("The app follows only the first account it sees.", Body);
        Assert.DoesNotContain("from the tray", Body);
        Assert.DoesNotContain("paused", Body);
    }

    [Fact]
    public void The_text_says_what_the_account_sends_and_what_the_server_keeps()
    {
        Assert.Contains("Your email address and password are sent to the Digital Life Analyzer server", Body);
        Assert.Contains("The server keeps your email address, a scrambled (hashed) form of your password", Body);
        Assert.Contains("whether tracking is on or stopped for your account and when that last changed", Body);
        Assert.Contains("never your password", Body);
        Assert.DoesNotContain("Nothing is sent anywhere unless", Body);       // no longer true once you sign in
    }

    [Fact]
    public void The_text_says_the_times_tracking_was_off_are_recorded_and_how()
    {
        Assert.Contains("records when tracking was off, from when to when, and why", Body);
        Assert.Contains("checks whether Chrome or Edge has a window open", Body);
        Assert.Contains("never sent anywhere, and are deleted after 30 days.", Body);
    }

    [Fact]
    public void The_text_says_what_is_recorded_websites_and_media_titles()
    {
        Assert.Contains("domain", Body);
        Assert.Contains("cleaned-up web address", Body);
        Assert.Contains("page title", Body);
        Assert.Contains("These website records never include private (incognito) windows.", Body);
        Assert.Contains("the title, artist and album that Windows media controls show", Body);
    }

    [Fact]
    public void The_text_says_up_front_that_the_active_window_is_screenshotted_and_read_with_OCR()
    {
        Assert.Contains("THIS APP TAKES SCREENSHOTS", Body);
        Assert.Contains("takes a screenshot of the window you are using", Body);
        Assert.Contains("OCR", Body);
        Assert.Contains("every program on this PC", Body);
        Assert.True(Body.IndexOf("SCREENSHOTS", StringComparison.Ordinal) < Body.IndexOf("WEBSITES", StringComparison.Ordinal));
    }

    [Fact]
    public void The_text_says_screenshot_and_text_stay_in_memory_and_only_category_program_and_timing_are_stored()
    {
        Assert.Contains("processed in this PC's memory only. They are never saved and never sent anywhere.", Body);
        Assert.Contains("Only this is stored: the category", Body);
        Assert.Contains("the name of the program", Body);
    }

    [Fact]
    public void The_text_is_honest_that_messages_typed_text_and_private_windows_can_be_read()
    {
        Assert.Contains("Everything visible in that window is read, including messages, email, documents, anything you have typed", Body);
        Assert.Contains("Private (incognito) browser windows are read too", Body);
    }

    [Fact]
    public void The_text_explains_excluding_programs_and_deleting_records()
    {
        Assert.Contains("excluded-apps.json", Body);
        Assert.Contains("No program is excluded until you add it.", Body);
        Assert.Contains("There is no delete button yet.", Body);
    }

    [Fact]
    public void The_old_promises_that_are_no_longer_true_are_gone()
    {
        foreach (var untrue in new[]
        {
            "No screenshots.", "NOT ACTIVE YET", "Nothing about the other programs on this PC is recorded",
            "never reads your messages", "no typed text", "Private (incognito) windows are never recorded", "audit log",
        })
            Assert.DoesNotContain(untrue, Body);
    }

    [Fact]
    public void The_text_no_longer_says_app_names_are_not_active_and_does_not_claim_to_record_idle()
    {
        Assert.DoesNotContain("planned features", Body);
        Assert.DoesNotContain("They do not run today", Body);
        Assert.DoesNotContain("names of the apps you use, and whether you are away or idle, are planned", Body);
        Assert.DoesNotContain("idle", Body, StringComparison.OrdinalIgnoreCase);       // idle tracking was removed: the text must not claim it
        Assert.DoesNotContain("away", Body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_text_tells_the_user_DLA_can_start_with_Windows_and_how_to_stop_that()
    {
        Assert.Contains("can start by itself when you sign in to Windows", Body);
        Assert.Contains("Windows Settings > Apps > Startup", Body);
        Assert.Contains("If you do not accept, or this consent is no longer on record, it does not start with Windows and nothing is recorded.", Body);
    }

    [Fact]
    public void The_text_says_data_stays_on_this_PC_for_30_days_and_only_encrypted_summaries_ever_leave()
    {
        Assert.Contains("stay on this PC", Body);
        Assert.Contains("30 days", Body);
        Assert.Contains("unless you turn on sync", Body);
        Assert.Contains("only encrypted daily summaries", Body);
        Assert.Contains("never your individual records", Body);
    }

    [Fact]
    public void The_text_is_honest_that_sync_is_not_end_to_end_encrypted_as_the_encryption_decision_requires()
    {
        Assert.Contains("not end-to-end encryption", Body);
        Assert.Contains("The server can read the summaries", Body);
    }

    [Fact]
    public void The_text_promises_no_saved_screenshots_or_keystroke_logging_and_that_tracking_is_optional()
    {
        Assert.Contains("It never saves a screenshot or the text read from it.", Body);
        Assert.Contains("No keystroke logging", Body);
        Assert.Contains("optional", Body);
        Assert.Contains("Stopping it needs a code and a working connection to the server.", Body);
        Assert.Contains("If you decline or close this window, nothing is recorded and nothing is saved", Body);
        Assert.Contains("Opening the app is not consent", Body);
    }

    [Fact]
    public void The_text_never_claims_tracking_is_on()
    {
        Assert.DoesNotContain("Tracking: ON", Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("is being recorded", Body, StringComparison.OrdinalIgnoreCase);
    }
}

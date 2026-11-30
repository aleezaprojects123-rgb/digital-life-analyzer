using Dla.Agent.Activity.Capture;
using Dla.Agent.Activity.Privacy;

namespace Dla.Agent.Tests;

/// <summary>
/// Unit tests for C8.3 Step 4B.1 capture coordinator models and interface.
/// Verifies proper construction, immutability, argument validation, serialization refusal, and diagnostic safety.
/// </summary>
public class ActivityCaptureCoordinatorModelTests
{
    // ── ActivityCaptureObservation Tests ─────────────────────────────────────

    [Fact]
    public void ActivityCaptureObservation_Construction_SetsPropertiesCorrectly()
    {
        var timestamp = new DateTimeOffset(2026, 11, 30, 9, 30, 0, TimeSpan.Zero);
        var veto = new PrivacyVetoResult(true, PrivacyVetoReason.Allowed);

        var obs = new ActivityCaptureObservation(
            timestampUtc: timestamp,
            processName: "devenv",
            privacyStatus: veto,
            captureSucceeded: true,
            ocrSucceeded: true,
            hasText: true);

        Assert.Equal(timestamp, obs.TimestampUtc);
        Assert.Equal("devenv", obs.ProcessName);
        Assert.True(obs.PrivacyStatus.IsAllowed);
        Assert.Equal(PrivacyVetoReason.Allowed, obs.PrivacyStatus.Reason);
        Assert.True(obs.CaptureSucceeded);
        Assert.True(obs.OcrSucceeded);
        Assert.True(obs.HasText);
    }

    [Fact]
    public void ActivityCaptureObservation_VetoedCycle_HandlesNullProcessSafely()
    {
        var timestamp = DateTimeOffset.UtcNow;
        var veto = new PrivacyVetoResult(false, PrivacyVetoReason.SessionLocked);

        var obs = new ActivityCaptureObservation(
            timestampUtc: timestamp,
            processName: null,
            privacyStatus: veto,
            captureSucceeded: false,
            ocrSucceeded: false,
            hasText: false);

        Assert.Null(obs.ProcessName);
        Assert.False(obs.PrivacyStatus.IsAllowed);
        Assert.Equal(PrivacyVetoReason.SessionLocked, obs.PrivacyStatus.Reason);
        Assert.False(obs.CaptureSucceeded);
        Assert.False(obs.OcrSucceeded);
        Assert.False(obs.HasText);
    }

    [Fact]
    public void ActivityCaptureObservation_IsNotSerializable()
    {
        var type = typeof(ActivityCaptureObservation);

        // Must not carry SerializableAttribute and must not implement ISerializable
        Assert.False(type.IsSerializable, "ActivityCaptureObservation must not be serializable.");
        Assert.DoesNotContain(typeof(System.Runtime.Serialization.ISerializable), type.GetInterfaces());
    }

    [Fact]
    public void ActivityCaptureObservation_ToString_ContainsOnlyDiagnosticMetadata()
    {
        var timestamp = new DateTimeOffset(2026, 11, 30, 9, 30, 0, TimeSpan.Zero);
        var veto = new PrivacyVetoResult(true, PrivacyVetoReason.Allowed);

        var obs = new ActivityCaptureObservation(
            timestampUtc: timestamp,
            processName: "code",
            privacyStatus: veto,
            captureSucceeded: true,
            ocrSucceeded: true,
            hasText: true);

        var str = obs.ToString();

        Assert.Contains("ActivityCaptureObservation", str, StringComparison.Ordinal);
        Assert.Contains("code", str, StringComparison.Ordinal);
        Assert.Contains("Allowed=True", str, StringComparison.Ordinal);
        Assert.Contains("Captured=True", str, StringComparison.Ordinal);
        Assert.Contains("Ocr=True", str, StringComparison.Ordinal);
        Assert.Contains("HasText=True", str, StringComparison.Ordinal);

        // Must not expose raw OCR content, pixels, or titles
        Assert.DoesNotContain("secret", str, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pixel", str, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("title", str, StringComparison.OrdinalIgnoreCase);
    }

    // ── CaptureSamplingOptions Tests ─────────────────────────────────────────

    [Fact]
    public void CaptureSamplingOptions_Default_HasReasonableValues()
    {
        var options = CaptureSamplingOptions.Default;

        Assert.Equal(TimeSpan.FromMilliseconds(1500), options.MinStabilityDuration);
        Assert.Equal(TimeSpan.FromSeconds(3), options.SamplingInterval);
    }

    [Fact]
    public void CaptureSamplingOptions_Custom_SetsPropertiesCorrectly()
    {
        var dwell = TimeSpan.FromSeconds(2);
        var interval = TimeSpan.FromSeconds(5);

        var options = new CaptureSamplingOptions(dwell, interval);

        Assert.Equal(dwell, options.MinStabilityDuration);
        Assert.Equal(interval, options.SamplingInterval);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-500)]
    public void CaptureSamplingOptions_ZeroOrNegativeDwell_ThrowsArgumentOutOfRangeException(int ms)
    {
        var dwell = TimeSpan.FromMilliseconds(ms);
        var interval = TimeSpan.FromSeconds(3);

        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureSamplingOptions(dwell, interval));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-1000)]
    public void CaptureSamplingOptions_ZeroOrNegativeInterval_ThrowsArgumentOutOfRangeException(int ms)
    {
        var dwell = TimeSpan.FromSeconds(1);
        var interval = TimeSpan.FromMilliseconds(ms);

        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureSamplingOptions(dwell, interval));
    }

    // ── IActivityCaptureCoordinator Interface Shape Tests ───────────────────

    [Fact]
    public void IActivityCaptureCoordinator_ImplementsIDisposable()
    {
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(IActivityCaptureCoordinator)));
    }

    [Fact]
    public void IActivityCaptureCoordinator_HasExpectedLifecycleMembers()
    {
        var type = typeof(IActivityCaptureCoordinator);

        var isRunningProp = type.GetProperty("IsRunning");
        Assert.NotNull(isRunningProp);
        Assert.Equal(typeof(bool), isRunningProp.PropertyType);

        var startMethod = type.GetMethod("Start");
        Assert.NotNull(startMethod);
        Assert.Equal(typeof(void), startMethod.ReturnType);
        Assert.Empty(startMethod.GetParameters());

        var stopMethod = type.GetMethod("Stop");
        Assert.NotNull(stopMethod);
        Assert.Equal(typeof(void), stopMethod.ReturnType);
        Assert.Empty(stopMethod.GetParameters());

        var eventInfo = type.GetEvent("ObservationCaptured");
        Assert.NotNull(eventInfo);
        Assert.Equal(typeof(Action<ActivityCaptureObservation>), eventInfo.EventHandlerType);
    }

    // Minimal fake implementation verifying interface can be implemented cleanly
    private sealed class FakeCoordinator : IActivityCaptureCoordinator
    {
        public bool IsRunning { get; private set; }
        public event Action<ActivityCaptureObservation>? ObservationCaptured;

        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void Dispose() => Stop();

        public void Emit(ActivityCaptureObservation obs) => ObservationCaptured?.Invoke(obs);
    }

    [Fact]
    public void FakeCoordinator_CanStartStopAndEmit()
    {
        using var coord = new FakeCoordinator();
        ActivityCaptureObservation? received = null;
        coord.ObservationCaptured += obs => received = obs;

        Assert.False(coord.IsRunning);
        coord.Start();
        Assert.True(coord.IsRunning);

        var testObs = new ActivityCaptureObservation(
            DateTimeOffset.UtcNow, "notepad", new PrivacyVetoResult(true, PrivacyVetoReason.Allowed),
            true, true, true);

        coord.Emit(testObs);
        Assert.NotNull(received);
        Assert.Equal("notepad", received.ProcessName);

        coord.Stop();
        Assert.False(coord.IsRunning);
    }
}

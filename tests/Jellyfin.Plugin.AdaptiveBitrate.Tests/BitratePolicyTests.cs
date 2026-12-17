using Jellyfin.Plugin.AdaptiveBitrate.Classification;
using Jellyfin.Plugin.AdaptiveBitrate.Configuration;
using Jellyfin.Plugin.AdaptiveBitrate.Policy;
using Xunit;

namespace Jellyfin.Plugin.AdaptiveBitrate.Tests;

public class BitratePolicyTests
{
    private static PluginConfiguration Configuration(long budget = 45_000_000, int reservePercent = 0)
        => new()
        {
            UploadBudgetBps = budget,
            ReservePercent = reservePercent,
            CeilingTvBps = 25_000_000,
            CeilingTabletBps = 12_000_000,
            CeilingPhoneBps = 8_000_000,
            CeilingWebBps = 15_000_000,
            FloorTvBps = 6_000_000,
            FloorTabletBps = 4_000_000,
            FloorPhoneBps = 2_000_000,
            FloorWebBps = 3_000_000,
        };

    private static AllocationResult Allocate(DeviceClass deviceClass, long usedBps, PluginConfiguration config)
        => new BitratePolicy().ComputeAllocation(deviceClass, usedBps, config);

    [Fact]
    public void Lone_stream_gets_class_ceiling()
    {
        Assert.Equal(8_000_000, Allocate(DeviceClass.Phone, 0, Configuration()).GrantBps);
        Assert.Equal(25_000_000, Allocate(DeviceClass.Tv, 0, Configuration()).GrantBps);
        Assert.False(Allocate(DeviceClass.Phone, 0, Configuration()).Contention);
    }

    [Fact]
    public void Never_exceeds_ceiling_even_with_full_budget_available()
    {
        Assert.Equal(8_000_000, Allocate(DeviceClass.Phone, 0, Configuration(500_000_000)).GrantBps);
    }

    [Fact]
    public void Second_stream_gets_budget_minus_used()
    {
        // 42 Mbps in use, 45 Mbps budget -> 3 Mbps remaining (above the 2 Mbps phone floor).
        AllocationResult result = Allocate(DeviceClass.Phone, 42_000_000, Configuration());

        Assert.Equal(3_000_000, result.GrantBps);
        Assert.False(result.Contention);
    }

    [Fact]
    public void Full_pipe_admits_at_floor_and_flags_contention()
    {
        // Oversubscribed: remaining is negative, so admit at floor.
        AllocationResult result = Allocate(DeviceClass.Phone, 60_000_000, Configuration());

        Assert.Equal(2_000_000, result.GrantBps);
        Assert.True(result.Contention);
    }

    [Fact]
    public void Reserve_reduces_remaining_before_admission()
    {
        // 50 Mbps upload with a 20% reserve = 40 Mbps shareable; 35 in use -> 5 Mbps remaining.
        AllocationResult result = Allocate(DeviceClass.Phone, 35_000_000, Configuration(budget: 50_000_000, reservePercent: 20));

        Assert.Equal(5_000_000, result.GrantBps);
        Assert.Equal(GrantReason.SharedUpload, result.Reason);
    }

    [Fact]
    public void Tv_uses_higher_floor_when_pipe_is_full()
    {
        AllocationResult result = Allocate(DeviceClass.Tv, 60_000_000, Configuration());

        Assert.Equal(6_000_000, result.GrantBps);
        Assert.True(result.Contention);
    }

    [Fact]
    public void Unknown_treated_as_web_uses_web_limits()
    {
        AllocationResult result = Allocate(DeviceClass.Unknown, 0, Configuration());

        Assert.Equal(15_000_000, result.GrantBps);
    }

    [Theory]
    [InlineData(null, 8_000_000, 8_000_000)]
    [InlineData(12_000_000, 8_000_000, 8_000_000)]
    [InlineData(5_000_000, 8_000_000, 5_000_000)]
    [InlineData(20_000_000, 3_000_000, 3_000_000)]
    public void CapToClientRequest_never_raises_the_cap(int? requested, long effective, int expected)
    {
        Assert.Equal(expected, BitratePolicy.CapToClientRequest(requested, effective));
    }

    // ---- v3: context-aware allocation, priority, preemption, slot pressure ----

    private static ActiveStream Stream(int priority, long bps, DeviceClass cls = DeviceClass.Tv, bool transcode = true, string id = "dev")
        => new(id + "-sess", id, "user" + priority, priority, cls, bps, transcode);

    [Fact]
    public void V3_lone_stream_gets_ceiling_no_preemption_no_force_by_default()
    {
        var config = Configuration();
        AllocationResult r = new BitratePolicy().ComputeAllocation(DeviceClass.Tv, 0, [], 0, config);

        Assert.Equal(25_000_000, r.GrantBps);
        Assert.Empty(r.Preemptions);
        Assert.False(r.SlotPressure);
        Assert.False(r.InjectForceTranscode); // no contention -> don't force transcode (direct-play when within budget)
    }

    [Fact]
    public void V3_preemption_disabled_never_plans_victims_even_when_starved()
    {
        var config = Configuration(); // EnablePreemption defaults false
        var others = new[] { Stream(priority: 0, bps: 40_000_000) };

        AllocationResult r = new BitratePolicy().ComputeAllocation(DeviceClass.Tv, 10, others, 1, config);

        Assert.Empty(r.Preemptions);
        Assert.True(r.Contention); // remaining 5M < TV floor 6M
        Assert.Equal(6_000_000, r.GrantBps); // floored, no room reclaimed
    }

    [Fact]
    public void V3_preemption_frees_room_from_lowest_priority_hog_for_a_vip()
    {
        var config = Configuration();
        config.EnablePreemption = true;
        var others = new[] { Stream(priority: 0, bps: 40_000_000, id: "guest") };

        AllocationResult r = new BitratePolicy().ComputeAllocation(DeviceClass.Tv, 10, others, 1, config);

        Assert.Single(r.Preemptions);
        Assert.Equal("guest", r.Preemptions[0].DeviceId);
        // freed = 40M current - 6M TV floor = 34M; remaining 5M + 34M = 39M -> clamp to 25M ceiling
        Assert.Equal(34_000_000, r.Preemptions[0].FreedBps);
        Assert.Equal(25_000_000, r.GrantBps);
        Assert.False(r.Contention);
    }

    [Fact]
    public void V3_never_preempts_equal_or_higher_priority()
    {
        var config = Configuration();
        config.EnablePreemption = true;
        // Existing stream is same priority as the incoming -> protected (threshold = 10 - 1 = 9; 10 !<= 9).
        var others = new[] { Stream(priority: 10, bps: 40_000_000, id: "peer") };

        AllocationResult r = new BitratePolicy().ComputeAllocation(DeviceClass.Tv, 10, others, 1, config);

        Assert.Empty(r.Preemptions);
        Assert.Equal(6_000_000, r.GrantBps); // stays floored; no one to reclaim from
    }

    [Fact]
    public void V3_picks_lowest_priority_first()
    {
        var config = Configuration();
        config.EnablePreemption = true;
        var others = new[]
        {
            Stream(priority: 5, bps: 20_000_000, id: "mid"),
            Stream(priority: 1, bps: 20_000_000, id: "low"),
        };

        AllocationResult r = new BitratePolicy().ComputeAllocation(DeviceClass.Tv, 10, others, 2, config);

        Assert.NotEmpty(r.Preemptions);
        Assert.Equal("low", r.Preemptions[0].DeviceId); // priority 1 chosen before priority 5
    }

    [Fact]
    public void V3_slot_pressure_disables_forced_transcode()
    {
        var config = Configuration();
        config.MaxConcurrentTranscodes = 2;

        AllocationResult r = new BitratePolicy().ComputeAllocation(DeviceClass.Tv, 0, [], activeTranscodes: 2, config);

        Assert.True(r.SlotPressure);
        Assert.False(r.InjectForceTranscode); // spare the encoder: let clients direct-play if they can
    }

    [Fact]
    public void ApplyActualPreemption_uses_actually_freed_room()
    {
        var config = Configuration();
        config.EnablePreemption = true;
        var policy = new BitratePolicy();
        var others = new[] { Stream(priority: 0, bps: 40_000_000, id: "guest") };
        AllocationResult planned = policy.ComputeAllocation(DeviceClass.Tv, 10, others, 1, config); // remaining 5M

        // Cooldown-skipped victim frees nothing: grant stays floored at the TV floor (6 Mbps), not lifted.
        AllocationResult none = policy.ApplyActualPreemption(planned, DeviceClass.Tv, 0, config);
        Assert.Equal(6_000_000, none.GrantBps);
        Assert.True(none.Contention);
        Assert.Equal(GrantReason.MinimumGuaranteed, none.Reason);

        // Full free: remaining 5M + 34M = 39M -> clamped to the 25 Mbps ceiling.
        Assert.Equal(25_000_000, policy.ApplyActualPreemption(planned, DeviceClass.Tv, 34_000_000, config).GrantBps);

        // Partial free: remaining 5M + 10M = 15M -> grant sits between floor and ceiling.
        AllocationResult partial = policy.ApplyActualPreemption(planned, DeviceClass.Tv, 10_000_000, config);
        Assert.Equal(15_000_000, partial.GrantBps);
        Assert.Equal(GrantReason.SharedUpload, partial.Reason);
    }

    [Fact]
    public void Grant_reason_reflects_the_binding_constraint()
    {
        var policy = new BitratePolicy();
        Assert.Equal(GrantReason.DeviceMaximum, policy.ComputeAllocation(DeviceClass.Phone, 0, Configuration()).Reason);
        Assert.Equal(GrantReason.SharedUpload, policy.ComputeAllocation(DeviceClass.Phone, 42_000_000, Configuration()).Reason);
        Assert.Equal(GrantReason.MinimumGuaranteed, policy.ComputeAllocation(DeviceClass.Phone, 60_000_000, Configuration()).Reason);
    }

    [Fact]
    public void Jellyfin_remote_limit_lowers_the_grant_but_never_raises_it()
    {
        var policy = new BitratePolicy();

        AllocationResult limited = policy.ComputeAllocation(DeviceClass.Tv, 0, [], 0, Configuration(), jellyfinLimitBps: 4_000_000);
        Assert.Equal(4_000_000, limited.GrantBps);
        Assert.Equal(GrantReason.JellyfinLimit, limited.Reason);

        AllocationResult higherLimit = policy.ComputeAllocation(DeviceClass.Tv, 0, [], 0, Configuration(), jellyfinLimitBps: 100_000_000);
        Assert.Equal(25_000_000, higherLimit.GrantBps);
        Assert.Equal(GrantReason.DeviceMaximum, higherLimit.Reason);

        // Even the guaranteed minimum yields to Jellyfin's lower limit.
        var full = new[] { Stream(priority: 0, bps: 60_000_000) };
        Assert.Equal(1_000_000, policy.ComputeAllocation(DeviceClass.Tv, 0, full, 0, Configuration(), jellyfinLimitBps: 1_000_000).GrantBps);
    }

    [Fact]
    public void Unconfigured_upload_uses_device_maximums_only()
    {
        var config = Configuration(budget: 0);
        var others = new[] { Stream(priority: 0, bps: 500_000_000) };

        AllocationResult r = new BitratePolicy().ComputeAllocation(DeviceClass.Phone, 0, others, 0, config);

        Assert.Equal(8_000_000, r.GrantBps);
        Assert.False(r.Contention);
    }

    [Fact]
    public void Preemption_gap_below_one_is_treated_as_one()
    {
        var config = Configuration();
        config.EnablePreemption = true;
        config.PreemptionMinPriorityGap = 0;
        var others = new[] { Stream(priority: 10, bps: 40_000_000, id: "peer") };

        AllocationResult r = new BitratePolicy().ComputeAllocation(DeviceClass.Tv, 10, others, 1, config);

        Assert.Empty(r.Preemptions); // equal priority is never preempted
    }

    [Fact]
    public void Contention_with_force_transcode_enabled_injects_condition()
    {
        var config = Configuration();
        var others = new[] { Stream(priority: 0, bps: 44_000_000) };

        AllocationResult r = new BitratePolicy().ComputeAllocation(DeviceClass.Tv, 0, others, 1, config);

        Assert.True(r.Contention);
        Assert.True(r.InjectForceTranscode);
    }
}

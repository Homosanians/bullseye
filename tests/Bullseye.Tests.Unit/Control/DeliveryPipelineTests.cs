using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// The delivery pipeline (urgency plus visible exceptions, built to grow): the level's channels in Settings, a
/// subscription's override, quiet hours and pause, any module's declared steps, then the critical guarantee. A module adds a step only through
/// its manifest (schema 2, <c>deliverySteps</c>), and the step runs only while the module is on.
/// </summary>
public sealed class DeliveryPipelineTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 3, 0, 0, TimeSpan.Zero);
    private static readonly string[] Both = ["push", "email"];

    private static Subscription Sub(NoticeLevel level, bool follows, params string[] channels) =>
        new("s1", "usera", "f1", channels, level, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null) { FollowsLevel = follows };

    private static DeliveryRequest Request(Subscription subscription, DeliverySettings? settings = null, string camera = "gate") => new(
        "usera",
        subscription,
        new Filter("f1", "Door", null, FilterVisibility.Public, null, null, 1, null, Now, Now),
        subscription.Level,
        new BoxEvent("e1", "onvif_profile_t", "tamper", camera, EventSeverity.Info, Now, null, "Tamper.", new Dictionary<string, string>()),
        Now,
        settings ?? DeliverySettings.Default,
        null,
        TimeZoneInfo.Utc,
        Both);

    private static DeliverySettings EmailOffFor(NoticeLevel level) => DeliverySettings.Default with
    {
        Off = new Dictionary<NoticeLevel, IReadOnlySet<string>> { [level] = new HashSet<string> { "email" } },
    };

    private static DeliveryPlan Plan(DeliveryRequest request) => DeliveryPipeline.BuiltInOnly(NullLogger.Instance).Plan(request);

    [Fact]
    public void A_subscription_that_follows_its_level_goes_by_the_levels_channels_in_settings()
    {
        DeliveryPlan plan = Plan(Request(Sub(NoticeLevel.Normal, follows: true, "push", "email"), EmailOffFor(NoticeLevel.Normal)));

        Assert.Equal(["push"], plan.Channels);
        Assert.Equal(NoticeDelivery.Sent, plan.Outcome);
    }

    [Fact]
    public void A_visible_override_goes_by_its_own_channels_whatever_the_level_says()
    {
        DeliveryPlan plan = Plan(Request(Sub(NoticeLevel.Normal, follows: false, "email"), EmailOffFor(NoticeLevel.Normal)));

        Assert.Equal(["email"], plan.Channels);
    }

    /// <summary>The guarantee of a critical filter is of its moment, not of a channel: where its level has none, nothing is sent, and the editor says so.</summary>
    [Fact]
    public void A_critical_filter_made_quieter_to_a_level_with_no_channel_sends_nothing()
    {
        Subscription quieter = Urgencies.Effective(Sub(NoticeLevel.Normal, follows: true) with { Nudge = -1 }, NoticeLevel.Critical);
        Assert.Equal((NoticeLevel.Important, true), (quieter.Level, quieter.Guaranteed));
        DeliverySettings none = DeliverySettings.Default with
        {
            Off = new Dictionary<NoticeLevel, IReadOnlySet<string>> { [NoticeLevel.Important] = new HashSet<string> { "push", "email" } },
        };

        Assert.Equal(NoticeDelivery.NoChannel, Plan(Request(quieter, none)).Outcome);
    }

    [Fact]
    public void Quiet_hours_and_pause_decide_the_outcome_and_critical_always_goes()
    {
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(new string('1', 24), 7)], out WeekSchedule? always));
        var quiet = DeliverySettings.Default with { QuietHours = always, PausedUntil = Now.AddHours(1) };

        Assert.Equal(NoticeDelivery.Paused, Plan(Request(Sub(NoticeLevel.Important, true), quiet)).Outcome);
        DeliveryPlan critical = Plan(Request(Sub(NoticeLevel.Critical, true), quiet));
        Assert.Equal(NoticeDelivery.Sent, critical.Outcome);
        Assert.Equal(Both, critical.Channels);
    }

    [Fact]
    public void A_notice_with_no_channel_is_no_channel()
    {
        DeliveryPlan plan = Plan(Request(Sub(NoticeLevel.Normal, true), DeliverySettings.Default with
        {
            Off = new Dictionary<NoticeLevel, IReadOnlySet<string>> { [NoticeLevel.Normal] = new HashSet<string>(Both) },
        }));

        Assert.Equal(NoticeDelivery.NoChannel, plan.Outcome);
    }

    /// <summary>A module's step, for the test: no e-mail about camera gate.</summary>
    private sealed class NoEmailAtTheGate : IModuleDeliveryPolicy
    {
        public string ModuleId => "plates";

        public string Id => "no_email_at_gate";

        public DeliveryPlan Apply(DeliveryRequest request, DeliveryPlan plan) =>
            request.Event.CameraId == "gate" ? plan with { Channels = [.. plan.Channels.Where(channel => channel != "email")] } : plan;
    }

    /// <summary>A step no manifest declares.</summary>
    private sealed class Undeclared : IModuleDeliveryPolicy
    {
        public string ModuleId => "plates";

        public string Id => "sneaky";

        public DeliveryPlan Apply(DeliveryRequest request, DeliveryPlan plan) => plan with { Channels = [] };
    }

    /// <summary>The plates manifest at schema 2 with a delivery step at slot 250, under the delivery permission.</summary>
    internal static ModuleRegistry RegistryWithStep(int order = 250, bool permission = true, int schema = 2)
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        manifest["schema"] = schema;
        manifest["deliverySteps"] = new JsonArray(new JsonObject { ["id"] = "no_email_at_gate", ["order"] = order, ["permission"] = ModuleDeliveryStep.DeliveryPermission });
        if (permission)
        {
            manifest["permissions"]!.AsArray().Add(new JsonObject { ["name"] = ModuleDeliveryStep.DeliveryPermission, ["level"] = "sensitive" });
        }

        return new ModuleRegistry([("plates.json", manifest.ToJsonString())], ManifestSchema.Builtin());
    }

    [Fact]
    public void A_modules_declared_step_runs_at_its_slot_and_changes_the_channels_by_its_rule()
    {
        ModuleRegistry registry = RegistryWithStep();
        var pipeline = new DeliveryPipeline([new NoEmailAtTheGate(), new Undeclared()], registry, null, NullLogger.Instance);

        Assert.Equal(["plates.sneaky"], pipeline.Refused);
        Assert.Equal(new ModuleDeliveryStep("no_email_at_gate", 250, ModuleDeliveryStep.DeliveryPermission), Assert.Single(registry.Find("plates")!.DeliverySteps));
        Assert.Equal(["push"], pipeline.Plan(Request(Sub(NoticeLevel.Normal, true))).Channels);
        Assert.Equal(Both, pipeline.Plan(Request(Sub(NoticeLevel.Normal, true), camera: "yard")).Channels);
    }

    [Fact]
    public void A_critical_notice_keeps_its_channels_when_a_step_takes_them_all()
    {
        var pipeline = new DeliveryPipeline([new TakesAll()], RegistryWithStep(), null, NullLogger.Instance);

        Assert.Equal(Both, pipeline.Plan(Request(Sub(NoticeLevel.Critical, true))).Channels);
        Assert.Equal(NoticeDelivery.NoChannel, pipeline.Plan(Request(Sub(NoticeLevel.Normal, true))).Outcome);
    }

    private sealed class TakesAll : IModuleDeliveryPolicy
    {
        public string ModuleId => "plates";

        public string Id => "no_email_at_gate";

        public DeliveryPlan Apply(DeliveryRequest request, DeliveryPlan plan) => plan with { Channels = [] };
    }

    [Fact]
    public async Task A_modules_step_does_not_run_while_the_module_is_off()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        var pipeline = new DeliveryPipeline([new NoEmailAtTheGate()], RegistryWithStep(), settings, NullLogger.Instance);

        Assert.False(settings.ResolveGlobal().Settings.Plates);
        Assert.Equal(Both, pipeline.Plan(Request(Sub(NoticeLevel.Normal, true))).Channels);
    }

    /// <summary>A module's step that always throws.</summary>
    internal sealed class Throws : IModuleDeliveryPolicy
    {
        public int Calls { get; private set; }

        public string ModuleId => "plates";

        public string Id => "no_email_at_gate";

        public DeliveryPlan Apply(DeliveryRequest request, DeliveryPlan plan)
        {
            Calls++;
            throw new InvalidOperationException("The module broke.");
        }
    }

    [Fact]
    public void A_step_that_throws_is_passed_over_and_the_plan_stands_as_before_it()
    {
        var pipeline = new DeliveryPipeline([new Throws()], RegistryWithStep(), null, NullLogger.Instance);

        DeliveryPlan normal = pipeline.Plan(Request(Sub(NoticeLevel.Normal, true), EmailOffFor(NoticeLevel.Normal)));
        DeliveryPlan critical = pipeline.Plan(Request(Sub(NoticeLevel.Critical, true)));

        Assert.Equal(["push"], normal.Channels);
        Assert.Equal((NoticeDelivery.Sent, NoticeDelivery.Sent), (normal.Outcome, critical.Outcome));
        Assert.Equal(Both, critical.Channels);
    }

    [Fact]
    public void A_step_that_keeps_failing_is_cut_off_and_its_module_shows_as_failed()
    {
        var step = new Throws();
        var pipeline = new DeliveryPipeline([step], RegistryWithStep(), null, NullLogger.Instance);

        for (int i = 0; i < DeliveryPipeline.BreakAfter + 2; i++)
        {
            Assert.Equal(Both, pipeline.Plan(Request(Sub(NoticeLevel.Normal, true))).Channels);
        }

        Assert.Equal(DeliveryPipeline.BreakAfter, step.Calls);
        Assert.Equal(["plates"], pipeline.FailedModules);
    }

    /// <summary>A module's step naming a channel the box does not send by.</summary>
    private sealed class OnlySms : IModuleDeliveryPolicy
    {
        public string ModuleId => "plates";

        public string Id => "no_email_at_gate";

        public DeliveryPlan Apply(DeliveryRequest request, DeliveryPlan plan) => plan with { Channels = ["sms"] };
    }

    [Fact]
    public void A_step_cannot_silence_critical_by_naming_a_channel_the_box_has_not()
    {
        var pipeline = new DeliveryPipeline([new OnlySms()], RegistryWithStep(), null, NullLogger.Instance);

        DeliveryPlan critical = pipeline.Plan(Request(Sub(NoticeLevel.Critical, true)));
        DeliveryPlan normal = pipeline.Plan(Request(Sub(NoticeLevel.Normal, true)));

        Assert.Equal(NoticeDelivery.Sent, critical.Outcome);
        Assert.Equal(Both, critical.Channels);
        Assert.Equal(NoticeDelivery.NoChannel, normal.Outcome);
    }

    [Theory]
    [InlineData(100, true, 2, "slot 100")]
    [InlineData(250, false, 2, "must run under notifications.delivery")]
    [InlineData(250, true, 1, "come with manifest schema 2")]
    public void A_manifest_whose_delivery_step_breaks_a_rule_turns_off_its_module_alone(int order, bool permission, int schema, string problem)
    {
        ModuleRegistry registry = RegistryWithStep(order, permission, schema);

        Assert.Empty(registry.All);
        IReadOnlyList<string> refused = Assert.Single(registry.Failed).Problems;

        Assert.Contains(refused, line => line.Contains(problem, StringComparison.Ordinal));
    }
}

using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// What a module may change about itself by sending another manifest, and what waits for a person: whatever would let it do more, or would
/// have it taken for another, waits.
/// </summary>
public sealed class ManifestChangeTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

    private static ModuleWords Words(string english, string? german = null) =>
        new(german is null ? new Dictionary<string, string> { ["en"] = english } : new Dictionary<string, string> { ["en"] = english, ["de"] = german });

    private static PackageEvent Kind(string kind, string name, string? icon = null) => new(kind, Words(name), icon);

    /// <summary>Made anew at each call, as two manifests that were read are: nothing in one is the same object as in another.</summary>
    private static PackageManifest Sent(TokenRights rights = TokenRights.SendEvents, string name = "Door contact", params PackageEvent[] events) =>
        new("door_contact", "0.1.0", Words(name, "Türkontakt"), "Jane Example", rights, events.Length > 0 ? events : [Kind("door_open", "Door opened", "door")]);

    private static AddedModule New(long number = 1) => new(
        number, null, null, 0, null, new Dictionary<string, ModuleWords>(), TokenRights.None, [], false, true, null,
        new ModuleKeyFacts("ann", "Ann", Start, null, null), Start, "Ann", null, null, 0, ModuleStage.Live);

    private static AddedModule Take(AddedModule held, PackageManifest sent)
    {
        (AddedModule after, string? refusal) = ManifestChange.Apply(held, sent);
        Assert.Null(refusal);
        return after;
    }

    private static AddedModule Allowed(PackageManifest? sent = null, long number = 1, params AddedModule[] others) =>
        ManifestChange.Allow(Take(New(number), sent ?? Sent()), others, ["dune"]);

    [Fact]
    public void A_first_manifest_waits_whole_and_nothing_of_it_is_in_force()
    {
        AddedModule module = Take(New(), Sent());

        Assert.Equal((null, Sent(), 1, TokenRights.None, false), (module.Manifest, module.Asked, module.Revision, module.Rights, module.Allowed));
    }

    [Fact]
    public void Before_it_is_allowed_any_change_is_another_request()
    {
        AddedModule module = Take(New(), Sent());

        // The kinds are on the screen of the request, so one of another name is not what was shown.
        AddedModule other = Take(module, Sent(events: Kind("door_open", "Gate opened", "door")));

        Assert.Equal((2, "Gate opened"), (other.Revision, other.Asked!.Events[0].Name.In("en")));
        Assert.Null(other.Manifest);
    }

    [Fact]
    public void Allow_puts_the_request_in_force_with_its_rights_and_the_cameras_that_were_chosen()
    {
        AddedModule module = Allowed(Sent(TokenRights.SendEvents | TokenRights.Read));

        Assert.Equal((Sent(TokenRights.SendEvents | TokenRights.Read), null, TokenRights.SendEvents | TokenRights.Read, true, 1),
            (module.Manifest, module.Asked, module.Rights, module.Allowed, module.Ordinal));
        Assert.Equal(["dune"], module.Cameras!);
    }

    [Fact]
    public void New_words_icon_version_and_kinds_act_at_once()
    {
        AddedModule held = Allowed();
        PackageManifest sent = Sent(events: [Kind("door_open", "The door is open", "gate"), Kind("door_forced", "Door forced")]) with { Version = "0.2.0" };

        AddedModule module = Take(held, sent);

        Assert.Equal(sent, module.Manifest);
        Assert.Null(module.Asked);
        Assert.Equal((held.Revision, held.Rights, true), (module.Revision, module.Rights, module.Allowed));
        Assert.Empty(module.OldKinds);
    }

    [Fact]
    public void A_kind_taken_out_keeps_its_words()
    {
        PackageEvent open = Kind("door_open", "Door opened"), bell = Kind("door_bell", "Bell");
        AddedModule held = Allowed(Sent(events: [open, bell]));

        AddedModule without = Take(held, Sent(events: open));
        Assert.Equal(["door_open"], without.Manifest!.Events.Select(each => each.Kind));
        Assert.Equal(("door_bell", Words("Bell")), Assert.Single(without.OldKinds.Select(each => (each.Key, each.Value))));

        // When it comes back, it has one name again: the one that is sent.
        AddedModule back = Take(without, Sent(events: [open, Kind("door_bell", "Doorbell")]));
        Assert.Empty(back.OldKinds);
        Assert.Equal("Doorbell", back.Manifest!.Events[1].Name.In("en"));
    }

    [Fact]
    public void A_module_that_names_its_kinds_anew_each_time_keeps_the_words_of_the_newest_old_ones_alone()
    {
        AddedModule module = Allowed(Sent(events: Kind("kind_0", "Kind 0")));
        for (int i = 1; i <= 100; i++)
        {
            module = Take(module, Sent(events: Kind($"kind_{i}", $"Kind {i}")));
        }

        // One that came back and went again is a new one among them, whatever its first time was.
        module = Take(module, Sent(events: Kind("kind_70", "Kind 70")));
        module = Take(module, Sent(events: Kind("kind_101", "Kind 101")));

        Assert.Equal(40, ManifestChange.MostOldKinds);
        Assert.Equal([.. Enumerable.Range(61, 40).Where(i => i != 70).Select(i => $"kind_{i}"), "kind_70"], module.OldKinds.Keys);
    }

    [Fact]
    public void Every_kind_of_a_manifest_that_is_replaced_whole_twice_keeps_its_words()
    {
        PackageEvent[] Full(string of) => [.. Enumerable.Range(0, 20).Select(i => Kind($"{of}_{i}", of))];
        AddedModule module = Allowed(Sent(events: Full("first")));

        module = Take(Take(module, Sent(events: Full("second"))), Sent(events: Full("third")));

        Assert.Equal(Full("first").Concat(Full("second")).Select(each => each.Kind), module.OldKinds.Keys);
    }

    [Fact]
    public void A_right_taken_out_acts_at_once()
    {
        AddedModule held = Allowed(Sent(TokenRights.SendEvents | TokenRights.Read | TokenRights.Images));

        AddedModule module = Take(held, Sent(TokenRights.SendEvents | TokenRights.Read));

        Assert.Equal((TokenRights.SendEvents | TokenRights.Read, null, true), (module.Rights, module.Asked, module.Allowed));

        // It was given up: to have it again is to ask.
        AddedModule again = Take(module, Sent(TokenRights.SendEvents | TokenRights.Read | TokenRights.Images));
        Assert.Equal(TokenRights.SendEvents | TokenRights.Read, again.Rights);
        Assert.NotNull(again.Asked);
    }

    public static TheoryData<string> WhatWaits => ["rights", "name", "a language of the name", "author"];

    [Theory]
    [MemberData(nameof(WhatWaits))]
    public void A_new_right_name_or_author_waits_and_the_module_works_as_before(string what)
    {
        AddedModule held = Allowed();
        PackageManifest sent = what switch
        {
            "rights" => Sent(TokenRights.SendEvents | TokenRights.Read),
            "name" => Sent(name: "Window contact"),
            "a language of the name" => Sent() with { Name = Words("Door contact", "Fensterkontakt") },
            _ => Sent() with { Author = "John Example" },
        } with
        { Version = "0.2.0", Events = [Kind("door_shut", "Door shut")] };

        AddedModule module = Take(held, sent);

        Assert.Equal((sent, held.Revision + 1), (module.Asked, module.Revision));
        Assert.Equal((TokenRights.SendEvents, true, held.Ordinal), (module.Rights, module.Allowed, module.Ordinal));
        // What needs no one's word is in force meanwhile.
        Assert.Equal(Sent() with { Version = "0.2.0", Events = sent.Events }, module.Manifest);

        AddedModule allowed = ManifestChange.Allow(module, [], null);
        Assert.Equal((sent, null, sent.Rights), (allowed.Manifest, allowed.Asked, allowed.Rights));
        // Its cameras are chosen on its own page; to allow a name is not to give it all of them.
        Assert.Equal(["dune"], allowed.Cameras!);
    }

    [Fact]
    public void A_request_for_the_same_stays_the_same_request_while_its_kinds_change()
    {
        AddedModule asked = Take(Allowed(), Sent(TokenRights.SendEvents | TokenRights.Read)) with { RefusedRevision = 2 };

        AddedModule edited = Take(asked, Sent(TokenRights.SendEvents | TokenRights.Read, events: Kind("door_shut", "Door shut")));
        Assert.Equal((2, 2, "door_shut", "door_shut"), (edited.Revision, edited.RefusedRevision, edited.Manifest!.Events[0].Kind, edited.Asked!.Events[0].Kind));

        AddedModule more = Take(edited, Sent(TokenRights.SendEvents | TokenRights.Read | TokenRights.Images));
        Assert.Equal(3, more.Revision);
    }

    [Fact]
    public void A_request_that_is_taken_back_waits_no_more_and_is_a_new_one_when_it_comes_again()
    {
        AddedModule asked = Take(Allowed(), Sent(TokenRights.SendEvents | TokenRights.Read));

        AddedModule back = Take(asked, Sent());
        Assert.Null(back.Asked);

        Assert.True(Take(back, Sent(TokenRights.SendEvents | TokenRights.Read)).Revision > asked.Revision);
    }

    [Fact]
    public void The_same_manifest_again_changes_nothing()
    {
        AddedModule waiting = Take(New(), Sent());
        AddedModule allowed = Allowed(Sent(events: [Kind("door_open", "Door opened"), Kind("door_bell", "Bell")]));
        allowed = Take(allowed, Sent());
        AddedModule askingMore = Take(allowed, Sent(TokenRights.SendEvents | TokenRights.Read));

        Assert.Equal(waiting, Take(waiting, Sent()));
        Assert.Equal(allowed, Take(allowed, Sent()));
        Assert.Equal(askingMore, Take(askingMore, Sent(TokenRights.SendEvents | TokenRights.Read)));
        Assert.Equal((1, 1, 2), (waiting.Revision, allowed.Revision, askingMore.Revision));
    }

    [Fact]
    public void Another_id_is_refused()
    {
        foreach (AddedModule held in new[] { Take(New(), Sent()), Allowed() })
        {
            (AddedModule after, string? refusal) = ManifestChange.Apply(held, Sent() with { Id = "window_contact" });

            Assert.Contains("Add it as another module", refusal, StringComparison.Ordinal);
            Assert.Same(held, after);
        }
    }

    [Theory]
    [InlineData(TokenRights.SendEvents)]
    [InlineData(TokenRights.Read)]
    public void A_module_whose_rights_were_lost_asks_for_them_again(TokenRights wants)
    {
        AddedModule lost = Allowed() with { Rights = TokenRights.None };

        AddedModule module = Take(lost, Sent(wants));

        Assert.Equal((false, Sent(wants), TokenRights.None), (module.Allowed, module.Asked, module.Rights));
        Assert.True(module.Revision > lost.Revision);
        Assert.Equal(wants, ManifestChange.Allow(module, [], ["pantry"]).Rights);
        Assert.Equal(["pantry"], ManifestChange.Allow(module, [], ["pantry"]).Cameras!);
    }

    [Fact]
    public void A_module_that_gives_up_all_its_rights_for_others_has_to_be_allowed_again()
    {
        AddedModule held = Take(Allowed(), Sent(TokenRights.SendEvents | TokenRights.Read)) with { RefusedRevision = 2 };

        AddedModule module = Take(held, Sent(TokenRights.Read));

        Assert.Equal((false, TokenRights.None, 3, Sent(TokenRights.Read)), (module.Allowed, module.Rights, module.Revision, module.Asked));
        Assert.Equal(module, ManifestChange.AskAgain(module));
    }

    [Fact]
    public void A_module_that_wants_no_right_has_none_and_is_not_asked_about_again()
    {
        AddedModule module = Allowed(Sent(TokenRights.None));

        Assert.Equal((true, TokenRights.None), (module.Allowed, module.Rights));
        Assert.Equal(module, Take(module, Sent(TokenRights.None)));
        Assert.Equal(module, ManifestChange.AskAgain(module));
    }

    [Fact]
    public void What_was_lost_is_asked_for_without_the_program()
    {
        AddedModule held = Allowed();
        Assert.Same(held, ManifestChange.AskAgain(held));
        AddedModule waiting = Take(New(), Sent());
        Assert.Same(waiting, ManifestChange.AskAgain(waiting));

        AddedModule module = ManifestChange.AskAgain(held with { Rights = TokenRights.None });
        Assert.Equal((false, Sent(), Sent(), held.Revision + 1), (module.Allowed, module.Asked, module.Manifest, module.Revision));

        // Without its words no one can say whose rights these were: it has none until it is allowed under the name it says next.
        AddedModule nameless = ManifestChange.AskAgain(held with { Manifest = null });
        Assert.Equal((false, null, TokenRights.None), (nameless.Allowed, nameless.Asked, nameless.Rights));
        AddedModule named = Take(nameless, Sent(name: "Bullseye security"));
        Assert.Equal((false, Sent(name: "Bullseye security")), (named.Allowed, named.Asked));
    }

    [Fact]
    public void A_second_identical_module_is_called_Door_contact_2_and_keeps_that_name_when_the_first_goes()
    {
        AddedModule first = Allowed(number: 1);
        AddedModule second = Allowed(null, 2, first);
        AddedModule third = Allowed(null, 3, first, second);

        Assert.Equal(["Door contact", "Door contact 2", "Door contact 3"], new[] { first, second, third }.Select(each => each.NameIn("en")));
        Assert.Equal("Türkontakt 2", second.NameIn("de"));

        // The first is gone: what the second asks for and is allowed next does not move its name.
        second = ManifestChange.Allow(Take(second, Sent(TokenRights.SendEvents | TokenRights.Read)), [third], null);
        Assert.Equal("Door contact 2", second.NameIn("en"));
    }

    [Fact]
    public void A_name_is_no_other_modules_in_any_language_nor_that_of_what_remains_of_one()
    {
        AddedModule remains = Allowed(number: 1) with { Stage = ModuleStage.Remains };
        Assert.Equal("Door contact 2", Allowed(null, 2, remains).NameIn("en"));

        // In German the two would be called the same.
        Assert.Equal("Gate contact 2", Allowed(Sent(name: "Gate contact"), 2, Allowed()).NameIn("en"));

        // One that calls itself what another is called by its number.
        AddedModule second = Allowed(null, 2, Allowed());
        PackageManifest posing = Sent() with { Name = Words("door contact 2") };
        Assert.Equal("door contact 2 2", Allowed(posing, 3, second).NameIn("en"));

        // One that is not allowed yet has no name to take.
        Assert.Equal("Door contact", Allowed(null, 2, Take(New(3), Sent())).NameIn("en"));
    }

    [Fact]
    public void A_new_name_that_is_allowed_is_numbered_among_those_of_that_name()
    {
        AddedModule first = Allowed(), second = Allowed(null, 2, first);
        PackageManifest window = Sent() with { Name = Words("Window contact") };

        AddedModule renamed = ManifestChange.Allow(Take(second, window), [first], null);
        Assert.Equal("Window contact", renamed.NameIn("en"));

        AddedModule another = ManifestChange.Allow(Take(first, window), [renamed], null);
        Assert.Equal("Window contact 2", another.NameIn("en"));
    }
}

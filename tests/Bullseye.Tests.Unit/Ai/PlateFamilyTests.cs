using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.Plates;
using Bullseye.Ai.Testing;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>The plate module's family, its least height, its vote and the reader's slot decoding. Synthetic texts only.</summary>
public sealed class PlateFamilyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_plate_below_min_height_is_not_read()
    {
        var family = new FakePlateFamily { PlateHeight = 20 };
        using ITier2Models models = family.Load(default);

        IReadOnlyList<Tier2Finding> low = models.Run(Frame(minHeight: "24"), default);
        IReadOnlyList<Tier2Finding> high = models.Run(Frame(minHeight: "20"), default);

        Assert.Empty(low);
        Assert.Single(high);
        Assert.Equal(1, family.ReadCount);
    }

    [Fact]
    public void The_least_height_is_the_catalogue_s_setting()
    {
        Assert.Equal(SettingPaths.PlateMinHeight, PlateModule.MinHeightSetting);
        Assert.Equal(SettingPaths.PlateFormats, PlateModule.FormatsSetting);
        Assert.Equal(0, PlateTier2Family.MinHeight(new Dictionary<string, string>()));
        Assert.Equal(24, PlateTier2Family.MinHeight(new Dictionary<string, string> { [SettingPaths.PlateMinHeight] = "24" }));
    }

    [Fact]
    public void A_job_s_reads_are_voted_into_one_with_the_picture_of_the_surest_read_that_agrees()
    {
        var family = new FakePlateFamily { Formats = Invented, Reads = [("Q12W", 0.9), ("Q14W", 0.7), ("Q12W", 0.95)] };
        using ITier2Models models = family.Load(default);
        List<Tier2Finding> found = [];
        for (int i = 0; i < 3; i++)
        {
            found.AddRange(models.Run(Frame(minHeight: "24", formats: """["zz-car"]"""), default));
        }

        Tier2Conclusion conclusion = Voted(models.Conclude(found));

        Assert.Equal("""{"text":"Q12W","format":"zz-car","country":"ZZ"}""", conclusion.ValueJson);
        Assert.Equal(2, conclusion.Finding);
        // The third slot: '2' (0.9 and 0.95) against '4' (0.7): their squares over the slot's whole weight.
        Assert.Equal(((0.9 * 0.9) + (0.95 * 0.95)) / 2.55, conclusion.Confidence, 6);
    }

    [Fact]
    public void A_read_that_fits_a_format_is_stored_with_its_format_and_country()
    {
        var family = new FakePlateFamily { Formats = Invented, Reads = [("Q12W", 0.9)] };
        using ITier2Models models = family.Load(default);

        Tier2Finding read = Assert.Single(models.Run(Frame(minHeight: "24", formats: """["zz-car"]"""), default));

        Assert.Equal("""{"text":"Q12W","format":"zz-car","country":"ZZ"}""", read.ValueJson);
        Assert.Equal(0.9, read.Confidence, 6);
    }

    [Fact]
    public void A_read_that_fits_a_format_is_kept_though_the_junk_guard_would_drop_it()
    {
        // One digit four times: junk for an unknown read, a plate for an (invented) format of four digits.
        IReadOnlyList<PlateFormat> digits = PlateFormats.Parse(PlateFormatTests.Formats(PlateFormatTests.Format("zz-car", pattern: """["N", "N", "N", "N"]""")));
        var family = new FakePlateFamily { Formats = digits, Reads = [("1111", 0.9)] };
        using ITier2Models models = family.Load(default);

        Assert.False(PlateTier2Family.Plausible("1111", []));
        Assert.Empty(models.Run(Frame(minHeight: "24", formats: "[]"), default));
        Assert.Single(models.Run(Frame(minHeight: "24", formats: """["zz-car"]"""), default));
    }

    [Fact]
    public void A_read_of_no_format_is_kept_as_unknown_at_its_own_confidence()
    {
        // Invented text with Q, which no Russian plate has, read surely in two frames.
        var family = new FakePlateFamily { Reads = [("ZZ42QQB", 0.95)] };
        using ITier2Models models = family.Load(default);

        Tier2Finding read = Assert.Single(models.Run(Frame(minHeight: "24"), default));
        Tier2Finding again = Assert.Single(models.Run(Frame(minHeight: "24"), default));
        Tier2Conclusion conclusion = Voted(models.Conclude([read, again]));

        Assert.Equal("""{"text":"ZZ42QQB","format":"unknown","unfitted":true}""", read.ValueJson);
        // Its own confidence, not held down: the ingest marks it low by its format (unknown), whatever the setting.
        Assert.Equal(0.95, read.Confidence, 6);
        Assert.Equal("""{"text":"ZZ42QQB","format":"unknown","unfitted":true}""", conclusion.ValueJson);
        Assert.Equal(0.95, conclusion.Confidence, 6);
    }

    [Fact]
    public void A_read_of_no_format_one_frame_made_is_not_kept()
    {
        // Taxi door lettering, a jacket's print, a shop sign: each read in one frame of its job, never again.
        var family = new FakePlateFamily { Reads = [("ZZ42QQB", 0.95)] };
        using ITier2Models models = family.Load(default);

        Tier2Finding read = Assert.Single(models.Run(Frame(minHeight: "24"), default));

        Assert.Empty(models.Conclude([read]));
    }

    [Fact]
    public void A_read_that_fits_a_format_one_frame_made_is_kept()
    {
        var family = new FakePlateFamily { Formats = Invented, Reads = [("Q12W", 0.9)] };
        using ITier2Models models = family.Load(default);

        Tier2Finding read = Assert.Single(models.Run(Frame(minHeight: "24", formats: """["zz-car"]"""), default));

        Assert.Equal(read.ValueJson, Voted(models.Conclude([read])).ValueJson);
    }

    [Fact]
    public void A_read_of_no_format_is_kept_when_two_frames_read_it_within_one_character()
    {
        // A blurred plate seldom reads the same twice: one character apart still agrees.
        var family = new FakePlateFamily { Reads = [("ZZ42QQB", 0.9), ("ZZ42QQ8", 0.8), ("ZZ42QQB", 0.9)] };
        using ITier2Models models = family.Load(default);
        List<Tier2Finding> found = [];
        for (int i = 0; i < 2; i++)
        {
            found.AddRange(models.Run(Frame(minHeight: "24"), default));
        }

        Assert.NotEmpty(models.Conclude(found));
    }

    [Fact]
    public void A_read_of_no_format_whose_frames_disagree_is_not_kept()
    {
        // Two frames, two different texts: lettering seen at two places of a moving taxi, never one plate.
        var family = new FakePlateFamily { Reads = [("ZZ42QQB", 0.9), ("KX17PLM", 0.95)] };
        using ITier2Models models = family.Load(default);
        List<Tier2Finding> found = [];
        for (int i = 0; i < 2; i++)
        {
            found.AddRange(models.Run(Frame(minHeight: "24"), default));
        }

        Assert.Equal(2, found.Count);
        Assert.Empty(models.Conclude(found));
    }

    [Fact]
    public void A_read_of_no_format_on_a_box_the_detector_doubts_is_not_kept()
    {
        // Two frames agree, but the detector scored the box below the least score each time.
        var family = new FakePlateFamily { Reads = [("ZZ42QQB", 0.9)], PlateScore = PlateTier2Family.UnfittedMinScore - 0.05 };
        using ITier2Models models = family.Load(default);
        List<Tier2Finding> found = [];
        for (int i = 0; i < 3; i++)
        {
            found.AddRange(models.Run(Frame(minHeight: "24"), default));
        }

        Assert.Equal(3, found.Count);
        Assert.Empty(models.Conclude(found));
    }

    [Fact]
    public void A_read_that_fits_a_format_on_a_box_the_detector_doubts_is_kept()
    {
        var family = new FakePlateFamily { Formats = Invented, Reads = [("Q12W", 0.9)], PlateScore = PlateTier2Family.UnfittedMinScore - 0.05 };
        using ITier2Models models = family.Load(default);

        Tier2Finding read = Assert.Single(models.Run(Frame(minHeight: "24", formats: """["zz-car"]"""), default));

        Assert.NotEmpty(models.Conclude([read]));
    }

    [Fact]
    public void Frames_vote_within_one_format_and_one_that_fits_outweighs_those_that_fit_none()
    {
        // Two blurred frames fit no format; one fits the invented format, less surely than they were read.
        var family = new FakePlateFamily { Formats = Invented, Reads = [("QQ1QW", 0.95), ("Q12W", 0.6), ("QQ1QW", 0.95)] };
        using ITier2Models models = family.Load(default);
        List<Tier2Finding> found = [];
        for (int i = 0; i < 3; i++)
        {
            found.AddRange(models.Run(Frame(minHeight: "24", formats: """["zz-car"]"""), default));
        }

        Tier2Conclusion conclusion = Voted(models.Conclude(found));

        Assert.Equal("""{"text":"Q12W","format":"zz-car","country":"ZZ"}""", conclusion.ValueJson);
        Assert.Equal(1, conclusion.Finding);
        Assert.Equal(0.6, conclusion.Confidence, 6);
    }

    [Fact]
    public void Of_two_formats_the_one_more_frames_fit_more_surely_wins()
    {
        var family = new FakePlateFamily { Formats = Invented, Reads = [("12QW", 0.9), ("Q12W", 0.7), ("12QW", 0.8)] };
        using ITier2Models models = family.Load(default);
        List<Tier2Finding> found = [];
        for (int i = 0; i < 3; i++)
        {
            found.AddRange(models.Run(Frame(minHeight: "24", formats: """["zz-car", "zy-car"]"""), default));
        }

        Tier2Conclusion conclusion = Voted(models.Conclude(found));

        Assert.Equal("""{"text":"12QW","format":"zy-car","country":"ZY"}""", conclusion.ValueJson);
        Assert.Equal(0, conclusion.Finding);
    }

    [Fact]
    public void The_track_s_plate_is_read_before_a_neighbour_s_that_scores_higher_outside_its_box()
    {
        var own = new PixelRect(700, 700, 120, 30);
        var neighbour = new PixelRect(1100, 300, 120, 30);
        var stages = new PlateStages(new TwoPlates([new PlateBox(neighbour, 0.95), new PlateBox(own, 0.6)]), new ReadsWhere());
        using ITier2Models models = new PlateTier2Family(_ => stages).Load(default);

        Tier2Finding read = Assert.Single(models.Run(Frame(minHeight: "24") with { Target = new PixelRect(600, 450, 400, 330) }, default));
        Tier2Finding anywhere = Assert.Single(models.Run(Frame(minHeight: "24"), default));

        Assert.Equal(own, read.Crop);
        Assert.Equal(neighbour, anywhere.Crop);
    }

    [Fact]
    public void Outside_the_box_the_plate_overlapping_it_most_wins()
    {
        var box = new PixelRect(0, 0, 100, 100);
        var half = new PlateBox(new PixelRect(80, 50, 40, 10), 0.5);
        var far = new PlateBox(new PixelRect(300, 300, 40, 10), 0.99);

        Assert.Equal(half, PlateTier2Family.Pick([far, half], box));
        Assert.Equal(far, PlateTier2Family.Pick([far, half], null));
        Assert.Null(PlateTier2Family.Pick([], box));
    }

    [Fact]
    public void A_plate_off_the_track_s_box_is_never_the_track_s()
    {
        // Gravel or paint the detector takes for a plate, beside the car: with a box, it is no one's plate.
        var box = new PixelRect(100, 100, 400, 200);
        var gravel = new PlateBox(new PixelRect(700, 450, 60, 20), 0.9);
        var justOutside = new PlateBox(new PixelRect(520, 250, 60, 20), 0.4);
        var onTheEdge = new PlateBox(new PixelRect(490, 250, 40, 20), 0.4);

        Assert.Null(PlateTier2Family.Pick([gravel], box));

        // Centred 50 px past the box's right edge: once the track's plate, now refused. That is the camera's clock beside a still car.
        Assert.Null(PlateTier2Family.Pick([gravel, justOutside], box));

        // The centre may lie past the edge by a twentieth of the box's size (20 px here), and 60 % of the plate on the box widened by a quarter.
        Assert.Equal(onTheEdge, PlateTier2Family.Pick([gravel, onTheEdge], box));
        Assert.Equal(0.25, PlateTier2Family.TargetMargin);
        Assert.Equal(0.05, PlateTier2Family.CentreMargin);
        Assert.Equal(0.6, PlateTier2Family.MinOverlapShare);

        // Without a box, as before: the highest score.
        Assert.Equal(gravel, PlateTier2Family.Pick([gravel, justOutside], null));
    }

    [Fact]
    public void A_plate_centred_beside_a_still_car_is_refused()
    {
        // The camera's clock beside a parked car: its centre 50 px past the box's right edge.
        var car = new PixelRect(100, 100, 400, 200);
        var clock = new PlateBox(new PixelRect(520, 250, 60, 20), 0.9);

        Assert.Null(PlateTier2Family.Pick([clock], car));
    }

    [Fact]
    public void A_plate_mostly_off_the_widened_box_is_refused()
    {
        // A large box isolates the overlap rule from the centre rule: its centre (515, 300) lies inside the box widened by 5 %
        // (x 80-520, y 90-310), but only 53 % of it on the box widened by 25 % (x 0-600, y 50-350).
        var car = new PixelRect(100, 100, 400, 200);
        var large = new PlateBox(new PixelRect(315, 200, 400, 200), 0.9);

        Assert.Null(PlateTier2Family.Pick([large], car));
    }

    [Fact]
    public void A_fast_car_s_plate_inside_its_reach_is_kept()
    {
        // The sub-stream box says the car is at the target; within the frame's time slack it moved 240 px right (the reach).
        var target = new PixelRect(600, 450, 400, 330);
        var reach = new PixelRect(600, 450, 640, 330);
        var plate = new PlateBox(new PixelRect(1040, 700, 120, 30), 0.8);

        Assert.Equal(plate, PlateTier2Family.Pick([plate], target, reach));
        Assert.Null(PlateTier2Family.Pick([plate], target, reach: null));
    }

    [Fact]
    public void An_approaching_car_s_plate_at_its_box_s_bottom_is_kept_between_records()
    {
        // A measured camera: records 200 ms apart (the path's least), the car coming down the picture 100 px per record. The frame is
        // 45 ms after a record, so the slack holds that record alone; the main picture already shows the car lower. Its plate straddles
        // the box's bottom edge (700), its centre 5 px below the 5 % margin (715): only the next record's box brackets it.
        (int, Bullseye.Ai.Domain.Detection.Box)[] path = [.. Enumerable.Range(0, 4).Select(k => (200 * k, Fraction(new PixelRect(600, 300 + (100 * k), 400, 300))))];
        DateTimeOffset moment = T0.AddMilliseconds(245);
        TimeSpan slack = new Bullseye.Ai.Host.Tier2.Tier2Limits().ReachSlack;
        PixelRect target = Pixels(CutOut.At(path, T0, moment)!.Value);
        PixelRect reach = Pixels(CutOut.Reach(path, T0, moment, slack)!.Value);
        var plate = new PlateBox(new PixelRect(740, 705, 120, 30), 0.8);

        Assert.Equal(new PixelRect(600, 400, 400, 300), target);
        Assert.Equal(plate, PlateTier2Family.Pick([plate], target, reach));
    }

    [Fact]
    public void The_clock_beside_a_parked_car_stays_refused_between_far_records()
    {
        // A parked car: records about a second apart, its box all but still. The clock beside it, centred 50 px past its right edge.
        (int, Bullseye.Ai.Domain.Detection.Box)[] path =
        [
            (0, Fraction(new PixelRect(100, 100, 400, 200))),
            (1000, Fraction(new PixelRect(101, 100, 400, 200))),
            (2000, Fraction(new PixelRect(100, 101, 400, 200))),
        ];
        DateTimeOffset moment = T0.AddMilliseconds(1045);
        TimeSpan slack = new Bullseye.Ai.Host.Tier2.Tier2Limits().ReachSlack;
        PixelRect target = Pixels(CutOut.At(path, T0, moment)!.Value);
        PixelRect reach = Pixels(CutOut.Reach(path, T0, moment, slack)!.Value);
        var clock = new PlateBox(new PixelRect(520, 250, 60, 20), 0.95);

        Assert.Null(PlateTier2Family.Pick([clock], target, reach));
    }

    private const int PictureWidth = 1920, PictureHeight = 1080;

    private static Bullseye.Ai.Domain.Detection.Box Fraction(PixelRect rect) =>
        new((float)rect.X / PictureWidth, (float)rect.Y / PictureHeight, (float)rect.Right / PictureWidth, (float)rect.Bottom / PictureHeight);

    private static PixelRect Pixels(Bullseye.Ai.Domain.Detection.Box box)
    {
        int x1 = (int)MathF.Round(box.X1 * PictureWidth), y1 = (int)MathF.Round(box.Y1 * PictureHeight);
        return new PixelRect(x1, y1, (int)MathF.Round(box.X2 * PictureWidth) - x1, (int)MathF.Round(box.Y2 * PictureHeight) - y1);
    }

    [Fact]
    public void A_real_plate_on_the_car_beats_an_osd_box_beside_it()
    {
        var car = new PixelRect(100, 100, 400, 200);
        var clock = new PlateBox(new PixelRect(520, 250, 60, 20), 0.95);
        var plate = new PlateBox(new PixelRect(250, 250, 100, 30), 0.5);

        Assert.Equal(plate, PlateTier2Family.Pick([clock, plate], car));
        Assert.Equal(plate, PlateTier2Family.Pick([clock, plate], car, car));
    }

    [Fact]
    public void A_plate_box_on_an_ignored_region_is_dropped_and_reported()
    {
        // The camera's clock at the top of the picture, learned as a place: the detector's box lies on it (IoU 0.88), so nothing is read.
        var clock = new PixelRect(1500, 40, 300, 40);
        var stages = new PlateStages(new TwoPlates([new PlateBox(clock, 0.9)]), new ReadsWhere());
        using ITier2Models models = new PlateTier2Family(_ => stages).Load(default);
        List<string> hits = [];

        IReadOnlyList<Tier2Finding> found = models.Run(Frame(minHeight: "24") with { Ignored = [new Tier2Ignored("p1", new PixelRect(1505, 42, 300, 40))], IgnoredHit = hits.Add }, default);

        Assert.Empty(found);
        Assert.Equal(["p1"], hits);
        Assert.Equal(0.8, PlateTier2Family.IgnoredIoU);
    }

    [Fact]
    public void A_real_plate_wins_when_the_osd_box_is_ignored()
    {
        // A car under the camera's clock: both boxes are centred on the car, and the clock scores higher, so without the place it is read.
        var car = new PixelRect(1400, 0, 500, 300);
        var clock = new PixelRect(1500, 40, 300, 40);
        var plate = new PixelRect(1550, 220, 120, 30);
        var stages = new PlateStages(new TwoPlates([new PlateBox(clock, 0.95), new PlateBox(plate, 0.6)]), new ReadsWhere());
        using ITier2Models models = new PlateTier2Family(_ => stages).Load(default);
        List<string> hits = [];

        Tier2Finding unfiltered = Assert.Single(models.Run(Frame(minHeight: "24") with { Target = car, Reach = car }, default));
        Tier2Finding read = Assert.Single(models.Run(
            Frame(minHeight: "24") with { Target = car, Reach = car, Ignored = [new Tier2Ignored("p1", clock)], IgnoredHit = hits.Add },
            default));

        Assert.Equal(clock, unfiltered.Crop);
        Assert.Equal(plate, read.Crop);
        Assert.Equal(["p1"], hits);
    }

    [Fact]
    public void A_fitted_read_on_an_ignored_region_is_kept_and_not_reported()
    {
        // A car parked on a learned place whose plate fits an enabled format: the box is read before it could be dropped, and kept, so the
        // control host sees it and un-learns the place. The place is not reported as used.
        var plate = new PixelRect(1500, 40, 300, 40);
        var stages = new PlateStages(new TwoPlates([new PlateBox(plate, 0.9)]), new ReadsAs("Q12W"));
        using ITier2Models models = new PlateTier2Family(_ => stages, Invented).Load(default);
        List<string> hits = [];

        Tier2Finding read = Assert.Single(models.Run(
            Frame(minHeight: "24", formats: """["zz-car"]""") with { Ignored = [new Tier2Ignored("p1", new PixelRect(1505, 42, 300, 40))], IgnoredHit = hits.Add },
            default));

        Assert.Equal(plate, read.Crop);
        Assert.Contains("\"format\":\"zz-car\"", read.ValueJson, StringComparison.Ordinal);
        Assert.Empty(hits);
    }

    [Fact]
    public void An_unfitted_read_on_an_ignored_region_is_dropped_after_it_is_read()
    {
        // The clock reads as no enabled format: dropped and reported, though it was read first.
        var clock = new PixelRect(1500, 40, 300, 40);
        var reader = new ReadsAs("Q12W");
        var stages = new PlateStages(new TwoPlates([new PlateBox(clock, 0.9)]), reader);
        using ITier2Models models = new PlateTier2Family(_ => stages, Invented).Load(default);
        List<string> hits = [];

        IReadOnlyList<Tier2Finding> found = models.Run(
            Frame(minHeight: "24", formats: """["zy-car"]""") with { Ignored = [new Tier2Ignored("p1", new PixelRect(1505, 42, 300, 40))], IgnoredHit = hits.Add },
            default);

        Assert.Empty(found);
        Assert.Equal(["p1"], hits);
        Assert.Equal(1, reader.Reads);
    }

    [Fact]
    public void A_plate_only_partly_on_an_ignored_region_is_kept()
    {
        // A real plate overlapping a learned place by an IoU of 0.3 is still read, and the place is not reported as used.
        var plate = new PixelRect(1500, 40, 300, 40);
        var stages = new PlateStages(new TwoPlates([new PlateBox(plate, 0.9)]), new ReadsWhere());
        using ITier2Models models = new PlateTier2Family(_ => stages).Load(default);
        List<string> hits = [];

        Tier2Finding read = Assert.Single(models.Run(
            Frame(minHeight: "24") with { Ignored = [new Tier2Ignored("p1", new PixelRect(1662, 40, 300, 40))], IgnoredHit = hits.Add },
            default));

        Assert.Equal(plate, read.Crop);
        Assert.Empty(hits);
    }

    [Theory]
    [InlineData("ZZ42QQB", true)]
    [InlineData("QX7K", true)]
    [InlineData("ZZ9", false)]
    [InlineData("000000", false)]
    [InlineData("088888", false)]
    // Two thirds one character passes: a prized plate of nine may hold one digit six times.
    [InlineData("K30000", true)]
    [InlineData("1Q1Z11K11", true)]
    [InlineData("Q1111111", false)]
    [InlineData("", false)]
    // No letter at all: a camera's date or clock, and Russia's car format allows no plate of digits only.
    [InlineData("20261128", false)]
    [InlineData("1230", false)]
    // The clock's digits misread as their look-alike letters, B for 8 and O for 0, are still digits only.
    [InlineData("B027311", false)]
    [InlineData("2O27B05", false)]
    // A letter that looks like no digit keeps it a plate's read.
    [InlineData("K027311", true)]
    public void An_unknown_format_read_must_not_look_like_junk(string text, bool plausible)
    {
        Assert.Equal(plausible, PlateTier2Family.Plausible(text, RuCar));
    }

    [Fact]
    public void A_read_of_look_alike_digits_is_kept_when_an_enabled_format_allows_digits_only()
    {
        IReadOnlyList<PlateFormat> digits = PlateFormats.Parse(PlateFormatTests.Formats(PlateFormatTests.Format("zz-car", pattern: """["N", "N", "N", "N"]""")));
        Assert.True(Assert.Single(digits).AllowsDigitsOnly);

        Assert.True(PlateTier2Family.Plausible("B027311", digits));
    }

    [Fact]
    public void A_digits_only_unknown_read_is_dropped()
    {
        var family = new FakePlateFamily { Reads = [("2026112", 0.9)] };
        using ITier2Models models = family.Load(default);

        Assert.Empty(models.Run(Frame(minHeight: "24", formats: """["ru-car"]"""), default));
        Assert.Equal(1, family.ReadCount);
    }

    [Fact]
    public void Russia_s_car_format_does_not_allow_digits_only()
    {
        Assert.False(Assert.Single(RuCar).AllowsDigitsOnly);
    }

    [Fact]
    public void An_unknown_format_read_that_is_junk_is_dropped_before_the_vote()
    {
        var family = new FakePlateFamily { Reads = [("000000", 0.9), ("ZZ9", 0.95), ("ZZ42QQB", 0.8)] };
        using ITier2Models models = family.Load(default);

        Assert.Empty(models.Run(Frame(minHeight: "24"), default));
        Assert.Empty(models.Run(Frame(minHeight: "24"), default));
        Tier2Finding kept = Assert.Single(models.Run(Frame(minHeight: "24"), default));

        Assert.Equal("""{"text":"ZZ42QQB","format":"unknown","unfitted":true}""", kept.ValueJson);
    }

    [Fact]
    public void A_job_that_read_nothing_concludes_nothing()
    {
        using ITier2Models models = new FakePlateFamily().Load(default);

        Assert.Empty(models.Conclude([]));
    }

    [Fact]
    public void The_models_name_both_files_and_unload_both()
    {
        var family = new FakePlateFamily();
        ITier2Models models = family.Load(default);

        Assert.Equal("fake-plate-detect+fake-plate-ocr", models.Model);
        Assert.Equal("plates", family.ModuleId);
        Assert.Equal(800, family.MaxCutOutSide);
        models.Dispose();
        Assert.Equal(1, family.Unloads);
    }

    [Fact]
    public void Each_slot_keeps_every_probability_and_reads_on_its_own_as_its_likeliest_character()
    {
        const string Alphabet = "AB1_";
        float[] output =
        [
            0.10f, 0.80f, 0.05f, 0.05f, // B
            0.20f, 0.10f, 0.60f, 0.10f, // 1
            0.01f, 0.01f, 0.01f, 0.97f, // pad
        ];

        PlateOutput slots = PlateOcrFamily.Decode(output, Alphabet, 3, '_');
        PlateRead read = slots.Greedy();

        Assert.Equal("B1", read.Text);
        Assert.Equal(0.6, read.Confidence, 5);
        Assert.Equal(0.2, slots.Probability(1, 0), 5);
        Assert.Throws<ArgumentException>(() => PlateOcrFamily.Decode(output.AsSpan(1), Alphabet, 3, '_'));
        Assert.Throws<ArgumentException>(() => PlateOcrFamily.Decode(output, Alphabet, 3, '#'));
    }

    [Fact]
    public void The_reader_gets_the_box_four_percent_wider_on_each_side_inside_the_frame()
    {
        Assert.Equal(new PixelRect(96, 48, 108, 34), PlateOcrFamily.Widen(new PixelRect(100, 50, 100, 30), 1920, 1080));
        Assert.Equal(new PixelRect(0, 0, 104, 32), PlateOcrFamily.Widen(new PixelRect(0, 0, 100, 30), 1920, 1080));
    }

    [Fact]
    public void Detector_rows_come_back_in_the_frame_s_pixels_best_first_above_the_floor()
    {
        // A 768 x 768 cut-out at (100, 200) letterboxed to 384: half scale, no padding.
        Bullseye.Ai.Domain.Detection.Letterbox letterbox = Bullseye.Ai.Domain.Detection.Letterbox.For(768, 768, 384, 384, "letterbox");
        float[] rows =
        [
            0, 10, 20, 60, 35, 0, 0.5f,
            0, 100, 100, 150, 120, 0, 0.9f,
            0, 1, 1, 2, 2, 0, 0.1f,
        ];

        IReadOnlyList<PlateBox> boxes = PlateDetectorFamily.Decode(rows, letterbox, new PixelRect(100, 200, 768, 768));

        Assert.Equal(2, boxes.Count);
        Assert.Equal(new PixelRect(300, 400, 100, 40), boxes[0].Rect);
        Assert.Equal(new PixelRect(120, 240, 100, 30), boxes[1].Rect);
    }

    /// <summary>A job's voted read, the raw record, which comes first; the consensus follows it (<see cref="PlateConsensusFamilyTests"/>).</summary>
    internal static Tier2Conclusion Voted(IReadOnlyList<Tier2Conclusion> concluded)
    {
        Assert.Equal(2, concluded.Count);
        Assert.DoesNotContain($"\"{PlateModule.ConsensusKey}\"", concluded[0].ValueJson, StringComparison.Ordinal);
        Assert.Contains($"\"{PlateModule.ConsensusKey}\":", concluded[1].ValueJson, StringComparison.Ordinal);
        return concluded[0];
    }

    private static Tier2Frame Frame(string minHeight, string? formats = null)
    {
        const int Width = 1920, Height = 1080;
        var frame = new DecodedFrame(T0, Width, Height, new byte[Width * Height * 3], new GreyPlane(160, 90, new byte[160 * 90]));
        var settings = new Dictionary<string, string> { [SettingPaths.PlateMinHeight] = minHeight };
        if (formats is not null)
        {
            settings[SettingPaths.PlateFormats] = formats;
        }

        return new Tier2Frame(frame, new CutOutArea(new PixelRect(500, 200, 800, 800), 0.48f), T0) { Settings = settings };
    }

    /// <summary>The shipped Russian car format alone.</summary>
    private static readonly IReadOnlyList<PlateFormat> RuCar = [.. PlateFormats.Builtin.Where(format => format.Id == "ru-car")];

    /// <summary>Two invented formats: ZZ's letter, digit, digit, letter, and ZY's digit, digit, letter, letter (none of them on by default).</summary>
    private static readonly IReadOnlyList<PlateFormat> Invented = PlateFormats.Parse(PlateFormatTests.Formats(
        PlateFormatTests.Format("zz-car"),
        PlateFormatTests.Format("zy-car", pattern: """["N", "N", "W", "W"]""", country: "ZY")));

    /// <summary>Finds the plates it was made with.</summary>
    private sealed class TwoPlates(IReadOnlyList<PlateBox> plates) : IPlateFinder
    {
        public string Model => "two";

        public string ModelVersion => "1";

        public string Device => "fake";

        public IReadOnlyList<PlateBox> Find(DecodedFrame frame, CutOutArea area, CancellationToken cancellation) => plates;

        public void Dispose()
        {
        }
    }

    /// <summary>Reads any plate as the made-up text it was given, and counts its reads.</summary>
    private sealed class ReadsAs(string text) : IPlateReader
    {
        public int Reads { get; private set; }

        public string Model => "as";

        public string ModelVersion => "1";

        public string Device => "fake";

        public PlateOutput Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation)
        {
            Reads++;
            return FakePlateFamily.Output(text, 0.9, 10);
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Reads any plate as one synthetic text.</summary>
    private sealed class ReadsWhere : IPlateReader
    {
        public string Model => "where";

        public string ModelVersion => "1";

        public string Device => "fake";

        public PlateOutput Read(DecodedFrame frame, PixelRect plate, CancellationToken cancellation) => FakePlateFamily.Output("XY12", 0.9, 10);

        public void Dispose()
        {
        }
    }
}

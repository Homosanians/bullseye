using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Testing;

namespace Bullseye.Tests.Unit.Ai;

public class ColorBlobDetectorTests
{
    [Fact]
    public void Magenta_is_a_person_and_cyan_a_vehicle_on_the_walker_frames()
    {
        using var detector = (ColorBlobDetector)new ColorBlobFamily().Create(DetectorFactoryTests.ColorBlobEntry, string.Empty, CancellationToken.None);

        foreach (double seconds in (double[])[0, 3, 6.5, 12])
        {
            Detection person = Assert.Single(detector.Detect(WalkerFrames.At(seconds), 0.1f));
            Assert.Equal("person", person.Label);
            Assert.Null(person.SubLabel);
            Assert.True(Box.IoU(person.Box, WalkerFrames.Fraction(WalkerFrames.Walker(seconds)!.Value)) > 0.9f, $"at {seconds} s");
        }

        foreach (double seconds in (double[])[15, 18.5, 22])
        {
            Detection vehicle = Assert.Single(detector.Detect(WalkerFrames.At(seconds), 0.1f));
            Assert.Equal("vehicle", vehicle.Label);
            Assert.Equal("car", vehicle.SubLabel);
            Assert.True(Box.IoU(vehicle.Box, WalkerFrames.Fraction(WalkerFrames.Car(seconds)!.Value)) > 0.9f, $"at {seconds} s");
        }

        Assert.Empty(detector.Detect(WalkerFrames.At(13.5), 0.1f));
    }

    [Fact]
    public void The_fake_says_what_it_is_and_drops_scores_below_the_floor()
    {
        using var detector = new ColorBlobDetector(DetectorFactoryTests.ColorBlobEntry);

        Assert.Equal("fake", detector.Device);
        Assert.Equal(ColorBlobFamily.FamilyName, detector.Family);
        Assert.Equal("colorblob", detector.Model);
        Assert.Empty(detector.Detect(WalkerFrames.At(6), 0.99f));
    }
}

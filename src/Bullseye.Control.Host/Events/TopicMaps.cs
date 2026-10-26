using System.Reflection;
using Bullseye.Control.Domain.Events;

namespace Bullseye.Control.Host.Events;

/// <summary>The topic map that ships with the box: <c>topic-map.json</c>, embedded in this assembly.</summary>
public static class TopicMaps
{
    private const string ResourceName = "topic-map.json";

    /// <summary>Reads the built-in map. The file is part of the build, so one that cannot be read is a defect and throws.</summary>
    public static TopicMap Builtin()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The topic map is not part of this build.");
        return TopicMap.Load(stream);
    }
}

namespace Bullseye.Ai.Domain.SmartSearch;

/// <summary>What the AI host knows of the smart search module: its id, its model tasks, its enrichment kinds and its constants.</summary>
public static class SmartSearchModule
{
    /// <summary>The module's manifest id.</summary>
    public const string Id = "smart_search";

    /// <summary>The model library's task of an image tower (<c>models.json</c>).</summary>
    public const string ImageTask = "image_embed";

    /// <summary>The model library's task of a text tower.</summary>
    public const string TextTask = "text_embed";

    /// <summary>A frame's finding before the job's reduction: one crop's or one scene's vector and attributes.</summary>
    public const string ImageKind = "image";

    /// <summary>One kept crop of a track as the job answers it (for the ingest): its own vector and its own attributes.</summary>
    public const string AppearanceKind = "appearance";

    /// <summary>A scene job's one answer: the whole frame's vector, no attributes.</summary>
    public const string SceneKind = "scene";

    /// <summary>The best this many crops of a job each keep their own vector (k = 3 from the model comparison, accepted 2026-11-15).</summary>
    public const int BestCrops = 3;

    /// <summary>
    /// An attribute value below this probability is not answered at all. A fixed constant (no
    /// measurement has set it yet); <c>smart_search.min_confidence</c> decides what passes a condition, above it.
    /// </summary>
    public const double AttributeFloor = 0.2;

    /// <summary>The square input of the image towers' cut-out, in pixels: the picks' least input (SigLIP 2 B/16-224).</summary>
    public const int CutOutInput = 224;
}

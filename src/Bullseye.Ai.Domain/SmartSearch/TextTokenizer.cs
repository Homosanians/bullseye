using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bullseye.Ai.Domain.SmartSearch;

/// <summary>
/// A text tower's tokenizer (1g Task 4), read from its model file's metadata (<c>bullseye.tokenizer</c>, written by
/// <c>tools/ModelExport/smart_search.py</c>), so a text model is one file. Pure, and safe to share once made. Two kinds:
/// <list type="bullet">
/// <item><c>sentencepiece-bpe</c> (SigLIP 2, Gemma's vocabulary as Hugging Face runs it): lower case, each space a <c>▁</c>, the whole
/// sentence one word, merges by rank, a character not in the vocabulary as its UTF-8 byte pieces, then <c>&lt;eos&gt;</c>; no
/// <c>&lt;bos&gt;</c>. A trimmed vocabulary keeps every piece made only of its export's characters (<c>TRIM</c> in
/// <c>tools/ModelExport/smart_search.py</c>: Latin a to z, Cyrillic, digits, ASCII punctuation, « » — – ‐ ‑ − … № ’ ‘ ‚ “ ” „ and the
/// no-break space, after lower-casing), so a sentence of only those characters gets exactly the upstream ids and vectors. Any other
/// character (é, ü, CJK, emoji) falls back to its bytes, where the upstream tokenizer may have had a piece: its vector differs.</item>
/// <item><c>clip-bpe</c> (MobileCLIP2, open_clip's <c>SimpleTokenizer</c>): spaces collapsed, lower case, the CLIP word pattern, each
/// word's bytes as CLIP's byte characters with <c>&lt;/w&gt;</c> on its last, merges by rank, between start and end of text. Not done
/// here: ftfy's mojibake repair and HTML unescaping, which a typed sentence does not need.</item>
/// </list>
/// Both cut a long sentence to the model's length, keeping the end token, and pad with the pad id.
/// </summary>
public sealed partial class TextTokenizer
{
    /// <summary>The metadata key of a text tower's tokenizer.</summary>
    public const string MetadataKey = "bullseye.tokenizer";

    public const string SentencePieceKind = "sentencepiece-bpe";
    public const string ClipKind = "clip-bpe";

    private const string EndOfWord = "</w>";

    private readonly string _kind;
    private readonly Dictionary<string, int> _vocab;
    private readonly Dictionary<long, (int Rank, int Id)> _merges;
    private readonly bool _lower;
    private readonly int _pad;
    private readonly int _start;
    private readonly int _end;
    private readonly int _unk;
    private readonly char _space;
    private readonly int[] _byteIds;
    private readonly string[] _byteChars;

    private TextTokenizer(string kind, Dictionary<string, int> vocab, IReadOnlyList<(string Left, string Right)> merges, bool lower, int length, int pad, int start, int end, int unk, char space, string[]? byteChars)
    {
        _kind = kind;
        _vocab = vocab;
        _lower = lower;
        Length = length;
        _pad = pad;
        _start = start;
        _end = end;
        _unk = unk;
        _space = space;
        _merges = new Dictionary<long, (int, int)>(merges.Count);
        for (int rank = 0; rank < merges.Count; rank++)
        {
            (string left, string right) = merges[rank];
            if (vocab.TryGetValue(left, out int a) && vocab.TryGetValue(right, out int b) && vocab.TryGetValue(left + right, out int merged))
            {
                _merges.TryAdd(Key(a, b), (rank, merged));
            }
        }

        _byteIds = new int[256];
        for (int b = 0; b < 256; b++)
        {
            _byteIds[b] = vocab.TryGetValue(string.Create(CultureInfo.InvariantCulture, $"<0x{b:X2}>"), out int id) ? id : unk;
        }

        _byteChars = byteChars ?? [];
    }

    /// <summary>The model's sequence length: every encoding is this long.</summary>
    public int Length { get; }

    /// <summary>Reads a tokenizer's metadata. Throws <see cref="JsonException"/>, <see cref="KeyNotFoundException"/> or <see cref="ArgumentException"/> when it is not one.</summary>
    public static TextTokenizer Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        string kind = root.GetProperty("kind").GetString() ?? string.Empty;
        var vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (JsonProperty piece in root.GetProperty("vocab").EnumerateObject())
        {
            vocab[piece.Name] = piece.Value.GetInt32();
        }

        var merges = new List<(string, string)>();
        foreach (JsonElement merge in root.GetProperty("merges").EnumerateArray())
        {
            merges.Add((merge[0].GetString() ?? string.Empty, merge[1].GetString() ?? string.Empty));
        }

        bool lower = root.TryGetProperty("lower", out JsonElement l) && l.GetBoolean();
        int length = root.GetProperty("length").GetInt32();
        int pad = root.GetProperty("pad").GetInt32();
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 2, nameof(json));
        return kind switch
        {
            SentencePieceKind => new TextTokenizer(kind, vocab, merges, lower, length, pad, start: -1, root.GetProperty("eos").GetInt32(), root.GetProperty("unk").GetInt32(),
                (root.GetProperty("space").GetString() ?? "▁")[0], null),
            ClipKind => new TextTokenizer(kind, vocab, merges, lower, length, pad, root.GetProperty("sot").GetInt32(), root.GetProperty("eot").GetInt32(), unk: 0, ' ',
                root.GetProperty("bytes").EnumerateArray().Select(each => each.GetString() ?? string.Empty).ToArray() is { Length: 256 } bytes
                    ? bytes
                    : throw new ArgumentException("A CLIP tokenizer needs its 256 byte characters.", nameof(json))),
            _ => throw new ArgumentException($"No tokenizer of the kind '{kind}'.", nameof(json)),
        };
    }

    /// <summary>The sentence's ids, <see cref="Length"/> of them.</summary>
    public long[] Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<int> ids = _kind == ClipKind ? Clip(text) : SentencePiece(text);
        long[] row = new long[Length];
        Array.Fill(row, _pad);
        for (int i = 0; i < ids.Count; i++)
        {
            row[i] = ids[i];
        }

        return row;
    }

    private List<int> SentencePiece(string text)
    {
        string normal = (_lower ? text.ToLowerInvariant() : text).Replace(' ', _space);
        var symbols = new List<int>(normal.Length);
        Span<byte> utf8 = stackalloc byte[4];
        foreach (Rune rune in normal.EnumerateRunes())
        {
            if (_vocab.TryGetValue(rune.ToString(), out int id))
            {
                symbols.Add(id);
                continue;
            }

            int count = rune.EncodeToUtf8(utf8);
            for (int i = 0; i < count; i++)
            {
                symbols.Add(_byteIds[utf8[i]]);
            }
        }

        Merge(symbols);
        if (symbols.Count > Length - 1)
        {
            symbols.RemoveRange(Length - 1, symbols.Count - (Length - 1));
        }

        symbols.Add(_end);
        return symbols;
    }

    private List<int> Clip(string text)
    {
        string clean = Spaces().Replace(text, " ").Trim();
        if (_lower)
        {
            clean = clean.ToLowerInvariant();
        }

        var ids = new List<int> { _start };
        foreach (Match word in ClipWords().Matches(clean))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(word.Value);
            var symbols = new List<int>(bytes.Length);
            for (int i = 0; i < bytes.Length; i++)
            {
                string piece = _byteChars[bytes[i]] + (i == bytes.Length - 1 ? EndOfWord : string.Empty);
                symbols.Add(_vocab.TryGetValue(piece, out int id) ? id : _unk);
            }

            Merge(symbols);
            ids.AddRange(symbols);
        }

        if (ids.Count > Length - 1)
        {
            ids.RemoveRange(Length - 1, ids.Count - (Length - 1));
        }

        ids.Add(_end);
        return ids;
    }

    /// <summary>Merges the pair of lowest rank, the leftmost on a tie, until no pair merges.</summary>
    private void Merge(List<int> symbols)
    {
        while (symbols.Count > 1)
        {
            int at = -1, bestRank = int.MaxValue, bestId = 0;
            for (int i = 0; i < symbols.Count - 1; i++)
            {
                if (_merges.TryGetValue(Key(symbols[i], symbols[i + 1]), out var merge) && merge.Rank < bestRank)
                {
                    (at, bestRank, bestId) = (i, merge.Rank, merge.Id);
                }
            }

            if (at < 0)
            {
                return;
            }

            symbols[at] = bestId;
            symbols.RemoveAt(at + 1);
        }
    }

    private static long Key(int left, int right) => ((long)left << 32) | (uint)right;

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    /// <summary>open_clip's word pattern.</summary>
    [GeneratedRegex(@"<start_of_text>|<end_of_text>|'s|'t|'re|'ve|'m|'ll|'d|[\p{L}]+|[\p{N}]|[^\s\p{L}\p{N}]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClipWords();
}

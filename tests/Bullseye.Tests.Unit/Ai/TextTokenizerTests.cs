using System.Text.Json;
using Bullseye.Ai.Domain.SmartSearch;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1g Task 4: the text towers' tokenizers on tiny vocabularies (the real ones' parity is checked on the model files, in the component tests).</summary>
public sealed class TextTokenizerTests
{
    private static readonly string[][] SentencePieceMerges = [["a", "b"], ["▁", "ab"]];

    [Fact]
    public void A_sentencepiece_sentence_is_lower_cased_merged_by_rank_and_ends_with_eos()
    {
        TextTokenizer tokenizer = SentencePiece(length: 8);

        // "C ab": c, then ▁ a b; (a, b) merges first (rank 0), then (▁, ab).
        Assert.Equal([7, 9, 1, 0, 0, 0, 0, 0], tokenizer.Encode("C ab"));
    }

    [Fact]
    public void A_character_outside_the_vocabulary_falls_back_to_its_bytes()
    {
        TextTokenizer tokenizer = SentencePiece(length: 8);

        // ж is D0 B6 in UTF-8.
        Assert.Equal([5, 10, 11, 1, 0, 0, 0, 0], tokenizer.Encode("aж"));
    }

    [Fact]
    public void A_long_sentence_is_cut_to_the_length_keeping_eos()
    {
        TextTokenizer tokenizer = SentencePiece(length: 4);

        Assert.Equal([7, 7, 7, 1], tokenizer.Encode("cccccc"));
    }

    [Fact]
    public void A_clip_sentence_is_cleaned_split_into_words_and_framed()
    {
        string[] bytes = [.. Enumerable.Range(0, 256).Select(b => ((char)(0x100 + b)).ToString())];
        string a = bytes['a'], b = bytes['b'];
        var vocab = new Dictionary<string, int>
        {
            [a] = 1,
            [b] = 2,
            [a + "</w>"] = 3,
            [b + "</w>"] = 4,
            [a + b + "</w>"] = 5,
            ["<start_of_text>"] = 6,
            ["<end_of_text>"] = 7,
        };
        string json = JsonSerializer.Serialize(new
        {
            kind = "clip-bpe",
            lower = true,
            length = 6,
            pad = 0,
            sot = 6,
            eot = 7,
            bytes,
            vocab,
            merges = new[] { new[] { a, b + "</w>" } },
        });
        TextTokenizer tokenizer = TextTokenizer.Parse(json);

        Assert.Equal([6, 5, 5, 7, 0, 0], tokenizer.Encode("  AB \t ab "));
        Assert.Equal([6, 3, 3, 3, 3, 7], tokenizer.Encode("a a a a a a a"));
    }

    [Fact]
    public void An_unknown_kind_is_refused()
    {
        Assert.Throws<ArgumentException>(() => TextTokenizer.Parse("""{"kind":"wordpiece","vocab":{},"merges":[],"length":8,"pad":0}"""));
    }

    private static TextTokenizer SentencePiece(int length)
    {
        var vocab = new Dictionary<string, int>
        {
            ["<pad>"] = 0,
            ["<eos>"] = 1,
            ["<bos>"] = 2,
            ["<unk>"] = 3,
            ["▁"] = 4,
            ["a"] = 5,
            ["b"] = 6,
            ["c"] = 7,
            ["ab"] = 8,
            ["▁ab"] = 9,
            ["<0xD0>"] = 10,
            ["<0xB6>"] = 11,
        };
        string json = JsonSerializer.Serialize(new
        {
            kind = "sentencepiece-bpe",
            lower = true,
            length,
            pad = 0,
            eos = 1,
            unk = 3,
            space = "▁",
            vocab,
            merges = SentencePieceMerges,
        });
        return TextTokenizer.Parse(json);
    }
}

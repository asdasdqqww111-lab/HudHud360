using HudHud360.AI;

namespace HudHud360.Tests;

/// <summary>HH-007 verification: real vocabulary training, Arabic/English round-trips, unknown-word
/// decomposition (never invented ids), date/number tokens, save/load integrity, ONNX gating.</summary>
public sealed class VocabularyTokenizerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hh360-tok-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static VocabularyTokenizer Trained()
    {
        var tok = new VocabularyTokenizer();
        tok.Train([
            "مرحبا بالعالم هذا اختبار حقيقي للتوكنيزر",
            "سلام عليكم اليوم يوم جميل في المدينة الكبيرة",
            "hello world this is a real tokenizer test",
            "the system has 360 components and many users",
            "التاريخ 2025-01-15 والوقت 12:30 الرقم 42000 مهم",
            "أحمد كتب كتابا في المدرسة عن سلام",
        ]);
        return tok;
    }

    [Fact]
    public void Arabic_and_english_roundtrip_through_ids()
    {
        var tok = Trained();
        Assert.True(tok.IsTrained);
        foreach (var text in new[] { "مرحبا بالعالم", "hello world", "سلام عليكم" })
        {
            var ids = tok.Encode(text);
            Assert.NotEmpty(ids);
            Assert.All(ids, id => Assert.InRange(id, 2, tok.Count - 1));
            Assert.Equal(VocabularyTokenizer.Normalize(text), tok.Decode(ids));
        }
    }

    [Fact]
    public void Unknown_word_decomposes_into_character_pieces_not_invented_ids()
    {
        var tok = Trained();
        // "ملاس" never appears in training, but every letter does (سلام/مرحبا/...).
        var ids = tok.Encode("ملاس");
        Assert.Equal(4, ids.Length); // one id per character piece
        Assert.All(ids, id => Assert.InRange(id, 2, tok.Count - 1));
        Assert.Equal("ملاس", tok.Decode(ids));
    }

    [Fact]
    public void Dates_times_and_numbers_stay_single_tokens()
    {
        var tok = Trained();
        Assert.Single(tok.Encode("2025-01-15"));
        Assert.Equal("2025-01-15", tok.Decode(tok.Encode("2025-01-15")));
        Assert.Single(tok.Encode("12:30"));
        Assert.Single(tok.Encode("42000"));
        Assert.Equal("42000", tok.Decode(tok.Encode("42000")));
    }

    [Fact]
    public void Arabic_normalization_unifies_spelling_variants()
    {
        Assert.Equal("احمد", VocabularyTokenizer.Normalize("أَحْمَدٌ"));
        Assert.Equal("مدرسه", VocabularyTokenizer.Normalize("مدرسة"));
        Assert.Equal(VocabularyTokenizer.Normalize("احمد كتب"), VocabularyTokenizer.Normalize("أحمد كتب"));
        var tok = Trained();
        Assert.Equal(tok.Encode("احمد"), tok.Encode("أحمد"));
    }

    [Fact]
    public void Save_then_load_preserves_ids_exactly()
    {
        var tok = Trained();
        var path = Path.Combine(_dir, "model.vocab.json");
        tok.Save(path);
        var loaded = VocabularyTokenizer.Load(path);
        Assert.Equal(tok.Count, loaded.Count);
        foreach (var text in new[] { "مرحبا بالعالم", "hello world 42000", "ملاس" })
            Assert.Equal(tok.Encode(text), loaded.Encode(text));
    }

    [Fact]
    public void Untrained_tokenizer_encodes_nothing()
    {
        var tok = new VocabularyTokenizer();
        Assert.False(tok.IsTrained);
        Assert.Empty(tok.Encode("hello مرحبا"));
    }

    [Fact]
    public void Load_rejects_malformed_vocabularies()
    {
        var notJson = Path.Combine(_dir, "bad1.json");
        File.WriteAllText(notJson, "this is not json");
        Assert.ThrowsAny<Exception>(() => VocabularyTokenizer.Load(notJson));

        var wrongHeader = Path.Combine(_dir, "bad2.json");
        File.WriteAllText(wrongHeader, """{"Tokens":["a","b","c"]}""");
        Assert.Throws<InvalidDataException>(() => VocabularyTokenizer.Load(wrongHeader));

        var duplicated = Path.Combine(_dir, "bad3.json");
        File.WriteAllText(duplicated, """{"Tokens":["<pad>","<unk>","x","x"]}""");
        Assert.Throws<InvalidDataException>(() => VocabularyTokenizer.Load(duplicated));
    }

    [Fact]
    public void Mixed_language_text_roundtrips()
    {
        var tok = Trained();
        const string text = "hello مرحبا بالعالم";
        Assert.Equal(VocabularyTokenizer.Normalize(text), tok.Decode(tok.Encode(text)));
    }
}

public sealed class OnnxEngineGatingTests
{
    [Fact]
    public void Engine_refuses_generation_without_model_and_vocabulary()
    {
        using var engine = new OnnxInferenceEngine(new Tokenizer());
        Assert.False(engine.CanGenerate);
        Assert.False(engine.TryLoad(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".onnx")));
        Assert.Null(engine.Generate("hello", new AiConfiguration())); // falls back to heuristic, never fake tokens
    }
}

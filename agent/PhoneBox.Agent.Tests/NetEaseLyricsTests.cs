using System.Text.Json;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// The NetEase Cloud Music source that runs before LRCLIB: the matching that must not take a cover for the song,
/// the制作信息 lines that must not be shown as lyrics, and the pure-music marker that must stop the fallback.
/// </summary>
public sealed class NetEaseLyricsTests
{
    private static JsonElement Song(string name, string artist, long durationMs, string album = "") =>
        JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            name,
            duration = durationMs,
            artists = new[] { new { name = artist } },
            album = new { name = album },
        })).RootElement;

    [Fact]
    public void Score_prefers_the_same_artist_and_length_over_a_cover()
    {
        // 实测: 搜 "晴天 周杰伦", 第一条是翻唱 "晴天 (原唱 周杰伦) / RyaVocal", 时长还对不上
        var original = Song("晴天", "周杰伦", 269_000);
        var cover = Song("晴天 (原唱 周杰伦)", "RyaVocal", 270_738);
        var a = NetEaseLyrics.Score(original, "周杰伦", "晴天", "周杰伦", 269);
        var b = NetEaseLyrics.Score(cover, "RyaVocal", "晴天", "周杰伦", 269);
        Assert.True(a > b, $"原唱({a}) 应该高于翻唱({b})");
        Assert.True(a >= 60, $"原唱应达到命中门槛, 实际 {a}");
        Assert.True(b < 60, $"翻唱应低于命中门槛, 实际 {b}");
    }

    [Fact]
    public void Album_breaks_a_tie_between_the_solo_and_the_duet()
    {
        // 实测: 播放器报 "雪 — 杜婧荧"(专辑 孤独的乐章, 226s), 网易云第一条却是独唱版(专辑 雪, 231s)
        var solo = Song("雪", "杜婧荧", 230_880, "雪");
        var duet = Song("雪", "杜婧荧/王艺翔", 226_094, "孤独的乐章");
        var a = NetEaseLyrics.Score(solo, "杜婧荧", "雪", "杜婧荧", 226, "孤独的乐章");
        var b = NetEaseLyrics.Score(duet, "杜婧荧/王艺翔", "雪", "杜婧荧", 226, "孤独的乐章");
        Assert.True(b > a, $"合唱版({b}) 应该高于独唱版({a})");
        Assert.True(b >= 60, $"合唱版应达到命中门槛, 实际 {b}");
    }

    [Fact]
    public void Score_rejects_a_song_of_a_very_different_length()
    {
        var shortEdit = Song("孤勇者", "陈奕迅", 120_000);
        Assert.True(NetEaseLyrics.Score(shortEdit, "陈奕迅", "孤勇者", "陈奕迅", 256) < 60);
    }

    [Fact]
    public void Credits_are_dropped_but_the_lyrics_stay()
    {
        const string lrc = """
            [00:00.000] 作词 : 周杰伦
            [00:01.000] 作曲 : 周杰伦
            [00:02.000] 编曲 : 周杰伦
            [00:03.000] 制作人 : 周杰伦
            [00:12.000] 故事的小黄花
            [00:16.500] 从出生那年就飘着
            """;
        var cleaned = NetEaseLyrics.StripCredits(lrc);
        Assert.DoesNotContain("作词", cleaned);
        Assert.DoesNotContain("制作人", cleaned);
        Assert.Contains("故事的小黄花", cleaned);
        Assert.Contains("[00:16.500] 从出生那年就飘着", cleaned);
    }

    [Fact]
    public void Plain_text_drops_the_stamps_and_the_credits()
    {
        var plain = NetEaseLyrics.PlainText("[00:00.000] 作词 : X\n[00:10.000] 第一句\n\n[00:20.000] 第二句\n");
        Assert.Equal("第一句\n第二句", plain);
    }

    [Theory]
    [InlineData("[00:05.000]纯音乐，请欣赏", true)]
    [InlineData("[00:05.000]此歌曲为没有填词的纯音乐，请您欣赏", true)]
    [InlineData("[00:05.000]故事的小黄花", false)]
    [InlineData("", false)]
    public void Instrumental_is_recognised(string lrc, bool expected) =>
        Assert.Equal(expected, NetEaseLyrics.IsInstrumental(lrc));

    [Fact]
    public void Normalize_ignores_case_punctuation_and_full_width_brackets()
    {
        Assert.Equal(NetEaseLyrics.Normalize("晴天 (Live)"), NetEaseLyrics.Normalize("晴天（live）"));
        Assert.NotEqual(NetEaseLyrics.Normalize("The Band"), NetEaseLyrics.Normalize("TheBandit"));
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>
/// Lyrics from NetEase Cloud Music's public web endpoints (music.163.com/api), asked by the agent before LRCLIB.
/// These endpoints are undocumented and unauthenticated: the search returns the catalogue's own results, so no
/// account, cookie or subscription is involved, and only the track's title, artist, album and length are sent.
/// A hit is a Synced lyrics result (LRC text) or an instrumental marker; a miss returns null and the caller falls
/// back to <see cref="LyricsService"/>'s LRCLIB lookup. Set PHONEBOX_LYRICS_NETEASE=0 to keep LRCLIB only.
/// </summary>
public sealed partial class NetEaseLyrics : IDisposable
{
    private const string Host = "https://music.163.com";
    // 网易云的接口没有文档, 不带 Referer/浏览器 UA 时容易被风控挡掉
    private const string BrowserUa = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 "
        + "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    // 命中判定门槛: 与 LRCLIB 那边一样, 同名同艺人优先, 时长差超过 20 秒基本是另一个版本
    private const int MinScore = 60;

    private static readonly string[] Suspect =
    [
        "原唱", "翻唱", "cover", "伴奏", "纯音乐", "dj版", "dj 版", "remix", "片段", "铃声", "翻自",
        "女声", "男声", "钢琴版", "吉他版", "karaoke",
    ];

    private readonly HttpClient _http;

    public NetEaseLyrics(HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            AutomaticDecompression = DecompressionMethods.All,
        })
        {
            BaseAddress = new Uri(Host),
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 1024 * 1024, // 一次搜索是短列表, 一首歌的歌词是几 KB
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(BrowserUa);
        _http.DefaultRequestHeaders.Referrer = new Uri(Host);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
    }

    /// <summary>这首歌的歌词, 或 null(网易云没有可信结果, 交给 LRCLIB)。</summary>
    public async Task<LyricsResult?> TryAsync(string title, string artist, string album, int seconds, CancellationToken ct)
    {
        // 与 LRCLIB 共用同一套标题清洗: 去掉 "(Official Video)"、"Artist - Song"、频道后缀等
        var (qTitle, qArtist) = LyricsService.CleanQuery(title, artist);
        if (qTitle.Length == 0) return null;
        var keyword = qArtist.Length > 0 ? $"{qTitle} {qArtist}" : qTitle;

        JsonDocument doc;
        try
        {
            doc = await GetJson("/api/search/get/web?s=" + Uri.EscapeDataString(keyword)
                + "&type=1&offset=0&limit=20", ct);
        }
        catch (Exception)
        {
            return null; // 搜索失败就是没结果: 不占用 LRCLIB 的退避, 只是降级
        }

        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("result", out var result)
                || !result.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array)
                return null;

            JsonElement? best = null;
            var bestScore = int.MinValue;
            var bestArtists = "";
            foreach (var song in songs.EnumerateArray())
            {
                if (song.ValueKind != JsonValueKind.Object) continue;
                var artists = ArtistsOf(song);
                var score = Score(song, artists, qTitle, qArtist, seconds, album);
                if (score > bestScore) { best = song; bestScore = score; bestArtists = artists; }
            }
            if (best is not { } hit || bestScore < MinScore) return null;

            var id = hit.TryGetProperty("id", out var idValue) && idValue.TryGetInt64(out var sid) ? sid : 0;
            if (id == 0) return null;

            JsonDocument lyricDoc;
            try
            {
                lyricDoc = await GetJson($"/api/song/lyric?id={id}&lv=-1&kv=-1&tv=-1", ct);
            }
            catch (Exception)
            {
                return null;
            }

            using (lyricDoc)
            {
                var lrc = lyricDoc.RootElement.TryGetProperty("lrc", out var lrcNode)
                    && lrcNode.ValueKind == JsonValueKind.Object
                    && lrcNode.TryGetProperty("lyric", out var text) && text.ValueKind == JsonValueKind.String
                    ? text.GetString() ?? "" : "";
                var title2 = hit.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : qTitle;
                if (IsInstrumental(lrc)) return new LyricsResult("ok", Instrumental: true);
                if (lrc.Trim().Length == 0) return null;

                var cleaned = StripCredits(lrc);
                if (TimedLine().IsMatch(cleaned))
                    return new LyricsResult("ok", Synced: cleaned, Plain: null, Instrumental: false);
                // 网易云偶尔只有未打轴歌词: 当作纯文本给手机分页显示, 仍比没有好
                var plain = PlainText(cleaned);
                return plain.Length > 0
                    ? new LyricsResult("ok", Synced: null, Plain: plain, Instrumental: false)
                    : null;
            }
        }
    }

    private async Task<JsonDocument> GetJson(string path, CancellationToken ct)
    {
        using var res = await _http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static string ArtistsOf(JsonElement song)
    {
        if (!song.TryGetProperty("artists", out var list) || list.ValueKind != JsonValueKind.Array) return "";
        var names = new List<string>();
        foreach (var a in list.EnumerateArray())
            if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String)
                names.Add(nm.GetString() ?? "");
        return string.Join("/", names.Where(x => x.Length > 0));
    }

    /// <summary>同名同艺人 + 专辑一致 + 时长接近者胜; 翻唱/伴奏类扣分, 时长差太远直接排除。</summary>
    internal static int Score(JsonElement song, string artists, string title, string artist, int seconds, string album = "")
    {
        var name = song.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
        var durMs = song.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0;
        var albumName = song.TryGetProperty("album", out var ab) && ab.ValueKind == JsonValueKind.Object
            && ab.TryGetProperty("name", out var an) && an.ValueKind == JsonValueKind.String ? an.GetString() ?? "" : "";
        var nt = Normalize(title);
        var ns = Normalize(name);
        var na = Normalize(artists);
        var nw = Normalize(artist);
        var score = 0;
        if (nt.Length > 0 && ns.Length > 0)
        {
            if (nt == ns) score += 100;
            else if (ns.Contains(nt) || nt.Contains(ns)) score += 45;
        }
        if (nw.Length > 0 && na.Length > 0)
        {
            if (nw == na) score += 60;
            else if (na.Contains(nw) || nw.Contains(na)) score += 25;
        }
        if (seconds > 0 && durMs > 0)
        {
            var off = Math.Abs(durMs - seconds * 1000L);
            score += off switch { <= 2000 => 40, <= 5000 => 20, <= 20000 => 5, _ => -120 };
        }
        // 同一首歌的独唱版/合唱版常常同名同艺人(播放器只报主唱)但时长不同, 专辑能分清
        var nal = Normalize(album);
        var nabl = Normalize(albumName);
        if (nal.Length > 0 && nabl.Length > 0)
        {
            if (nal == nabl) score += 30;
            else if (nal.Contains(nabl) || nabl.Contains(nal)) score += 15;
        }
        var hay = (name + " " + artists).ToLowerInvariant();
        if (Suspect.Any(hay.Contains)) score -= 80;
        return score;
    }

    /// <summary>去掉标点/空格/全角符号后的比较串, 让 "晴天 (Live)" 与 "晴天"、"A/B" 与 "A / B" 能对上。</summary>
    internal static string Normalize(string s) => Noise().Replace((s ?? "").ToLowerInvariant(), "");

    /// <summary>"纯音乐，请欣赏" 这类标记: 命中即按纯音乐返回, 不能再降级去问 LRCLIB(否则会配到别人的词)。</summary>
    internal static bool IsInstrumental(string lrc)
    {
        if (lrc.Length == 0) return false;
        var text = PlainText(lrc);
        return text.Contains("纯音乐") || text.Contains("此歌曲为没有填词的纯音乐");
    }

    /// <summary>去掉制作信息行: 网易云歌词开头常是 "作词 : X / 作曲 : Y / 编曲 : Z", 直接渲染会让手机第一句显示工作人员名单。</summary>
    internal static string StripCredits(string lrc)
    {
        var sb = new StringBuilder(lrc.Length);
        foreach (var line in lrc.Replace("\r\n", "\n").Split('\n'))
        {
            var m = CreditLine().Match(line);
            if (m.Success) continue;
            sb.Append(line).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>LRC 的纯文本(去掉时间戳与空行), 用作 plain 歌词。</summary>
    internal static string PlainText(string lrc)
    {
        var sb = new StringBuilder();
        foreach (var line in lrc.Replace("\r\n", "\n").Split('\n'))
        {
            var text = Stamp().Replace(line, "").Trim();
            if (text.Length > 0 && !CreditLine().IsMatch(text)) sb.Append(text).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    public void Dispose() => _http.Dispose();

    [GeneratedRegex(@"[\s\-_·、,，.。/\\|!！?？'""“”‘’()（）\[【】\]<>《》&＆:：;；~～—…]+")]
    private static partial Regex Noise();

    [GeneratedRegex(@"^\s*(?:\[\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?\]\s*)*\s*(?:作词|作曲|编曲|制作人|监制|出品|录音|混音|母带|吉他|贝斯|鼓|键盘|和声|弦乐|统筹|企划|发行|词|曲|OP|SP)\s*[:：]",
        RegexOptions.IgnoreCase)]
    private static partial Regex CreditLine();

    [GeneratedRegex(@"\[\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?\]")]
    private static partial Regex Stamp();

    [GeneratedRegex(@"(?m)^\s*(?:\[\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?\]\s*)+")]
    private static partial Regex TimedLine();
}

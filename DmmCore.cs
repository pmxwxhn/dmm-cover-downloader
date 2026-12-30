using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DmmCover;

public enum CoverType
{
    Landscape,   // DMM 官方 2K 高清横版
    Portrait,    // tenhow 高清竖版
    Both,
}

public sealed class DownloadOptions
{
    public string OutputDir { get; set; } = "";
    public bool Overwrite { get; set; }
    public CoverType Type { get; set; } = CoverType.Landscape;
}

public sealed record DownloadResult(string Code, bool Ok, string Message, string Source, string? FilePath, string Kind = "");

public sealed class TenhowEntry
{
    public string Code { get; init; } = "";
    public string Asin { get; init; } = "";
    public string Cid { get; init; } = "";
    public string Actor { get; init; } = "";
}

/// <summary>
/// 两种封面来源：
///   1) 2K 高清横版 —— DMM 官方 awsimgsrc CDN：/pics_dig/digital/video/{cid}/{cid}pl.jpg（约 2184×1468）
///   2) 高清竖版 —— tenhow.net 镜像：/images/{ASIN}.jpg（约 1056×1500）
/// </summary>
public static class DmmCore
{
    private static readonly Regex CodeRx = new(@"^([A-Za-z]+)-?(\d+)$", RegexOptions.Compiled);
    private static readonly Regex TailDigitsRx = new(@"^(.*?)(\d+)$", RegexOptions.Compiled);
    private static readonly Regex CidRx = new(@"^[a-z0-9_]+$", RegexOptions.Compiled);

    private const int HdMinWidth = 1200;

    // 番号系列的 DMM content id 常用前缀（取自 mdcx dmm_direct 的静态前缀表，2026-12 实测可用）
    private static readonly Dictionary<string, string> SeriesPrefix = new(StringComparer.OrdinalIgnoreCase)
    {
        ["abf"] = "436", ["avop"] = "49", ["ayb"] = "13", ["bdsr"] = "h_1454", ["bkd"] = "17",
        ["bokd"] = "h_995", ["cre"] = "77", ["dandy"] = "1", ["dism"] = "1", ["dldss"] = "1",
        ["dok"] = "41", ["dvdes"] = "1", ["fcdss"] = "1", ["fone"] = "h_491", ["fsdss"] = "1",
        ["fset"] = "1", ["gg"] = "13", ["ggg"] = "h_113", ["gs"] = "1", ["gvg"] = "13",
        ["gvh"] = "13", ["hodv"] = "5642", ["hunt"] = "1", ["husr"] = "h_1454", ["hzgd"] = "h_1100",
        ["kmhrs"] = "1", ["ksvr"] = "h_1374", ["madm"] = "49", ["mbd"] = "433", ["milk"] = "h_1240",
        ["mmgh"] = "1", ["momj"] = "18", ["mxgs"] = "h_068", ["nact"] = "h_237", ["ntrd"] = "18",
        ["onez"] = "118", ["ovg"] = "13", ["ppd"] = "143", ["rct"] = "1", ["rctd"] = "1",
        ["sdab"] = "1", ["sdam"] = "1", ["sdde"] = "1", ["sdfk"] = "1", ["sdjs"] = "1",
        ["sdmf"] = "1", ["sdmm"] = "1", ["sdms"] = "1", ["sdmt"] = "1", ["sdmu"] = "1",
        ["sdnm"] = "1", ["skmj"] = "h_1324", ["sma"] = "42", ["ssnd"] = "h_205", ["star"] = "1",
        ["stars"] = "1", ["start"] = "1", ["svdvd"] = "1", ["sw"] = "1", ["t28"] = "55",
        ["umd"] = "143", ["vandr"] = "1", ["vrtm"] = "h_910", ["wanz"] = "3", ["ymd"] = "h_189",
        ["zmen"] = "h_1371",
    };

    private static readonly Dictionary<string, string[]> ExtraPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sw"] = new[] { "h_113" },
        ["bdsr"] = new[] { "57" },
        ["husr"] = new[] { "57" },
        ["sma"] = new[] { "83" },
        ["gigl"] = new[] { "h_860" },
    };

    private static readonly string[] CommonPrefixes = { "", "1", "13", "49", "436", "118", "55", "57", "83", "5642" };

    public static (string Code, string Brand, string Num, string Key)? Parse(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim().ToUpperInvariant().Replace('_', '-');
        var m = CodeRx.Match(s);
        if (!m.Success) return null;
        string brand = m.Groups[1].Value.ToUpperInvariant();
        string num = m.Groups[2].Value;
        return (brand + "-" + num, brand, num, KeyOf(brand, num));
    }

    private static string KeyOf(string brand, string num)
    {
        var t = num.TrimStart('0');
        if (t.Length == 0) t = "0";
        return brand.ToUpperInvariant() + t;
    }

    public static Dictionary<string, TenhowEntry> LoadTenhowMap(string path)
    {
        var dict = new Dictionary<string, TenhowEntry>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return dict;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var v = prop.Value;
                if (v.ValueKind != JsonValueKind.Object) continue;
                string code = v.TryGetProperty("code", out var c) ? c.GetString() ?? "" : "";
                string asin = v.TryGetProperty("asin", out var a) ? a.GetString() ?? "" : "";
                string cid = v.TryGetProperty("cid", out var d) ? d.GetString() ?? "" : "";
                string actor = v.TryGetProperty("actor", out var e) ? e.GetString() ?? "" : "";
                if (code.Length == 0 || asin.Length == 0) continue;
                var m = CodeRx.Match(code.Trim().ToUpperInvariant());
                if (!m.Success) continue;
                dict[KeyOf(m.Groups[1].Value, m.Groups[2].Value)] = new TenhowEntry
                {
                    Code = code, Asin = asin, Cid = cid, Actor = actor
                };
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("LoadTenhowMap", ex);
        }
        return dict;
    }

    public static async Task<List<DownloadResult>> DownloadAsync(string raw, DownloadOptions opt, HttpClient http,
        Dictionary<string, TenhowEntry> tenhow, CancellationToken ct)
    {
        if (raw.TrimStart().StartsWith("FC2", StringComparison.OrdinalIgnoreCase))
            return new() { new(raw.Trim().ToUpperInvariant(), false, "FC2 无对应封面", "", null) };

        var parsed = Parse(raw);
        if (parsed == null) return new() { new(raw.Trim(), false, "无法解析番号", "", null) };
        var (code, brand, num, key) = parsed.Value;

        string? tenhowCid = tenhow.TryGetValue(key, out var entry) ? entry.Cid : null;
        var results = new List<DownloadResult>(2);

        if (opt.Type is CoverType.Landscape or CoverType.Both)
            results.Add(await DownloadLandscapeAsync(code, brand, num, tenhowCid, opt, http, ct));

        if (opt.Type is CoverType.Portrait or CoverType.Both)
            results.Add(await DownloadPortraitAsync(code, brand, num, tenhowCid, opt, http, tenhow, ct));

        return results;
    }

    private static async Task<DownloadResult> DownloadPortraitAsync(string code, string brand, string num,
        string? tenhowCid, DownloadOptions opt, HttpClient http, Dictionary<string, TenhowEntry> tenhow, CancellationToken ct)
    {
        string outPath = Path.Combine(opt.OutputDir, code + ".jpg");
        if (!opt.Overwrite && File.Exists(outPath))
            return new(code, true, "已存在，跳过", "本地", outPath, "竖版");

        // 1) 优先 DMM 官方 awsimgsrc ps.jpg：同一张正封、画质更高（约 1032×1468 / 1496×2162，约 200–680 KB）
        var candidates = BuildLandscapeCandidates(brand, num, tenhowCid);
        bool officialOnlyThumb = false;
        foreach (var cid in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var url = $"https://awsimgsrc.dmm.co.jp/pics_dig/digital/video/{cid}/{cid}ps.jpg";
            var (bytes, err) = await GetWithRetryAsync(http, url, ct);
            if (bytes == null)
            {
                if (err != "404") AppLog.Write($"PS miss {code} cid={cid} err={err}");
                continue;
            }

            var size = JpegSize(bytes);
            if (size == null) continue;

            if (size.Value.w >= 600 && size.Value.h > size.Value.w)
            {
                var writeErr = await TryWriteAsync(outPath, bytes, ct);
                if (writeErr != null) return new(code, false, writeErr, "", null, "竖版");
                AppLog.Write($"PS {code} cid={cid} {size.Value.w}x{size.Value.h} {bytes.Length}B");
                return new(code, true, $"{size.Value.w}×{size.Value.h}", "DMM 官方竖版", outPath, "竖版");
            }

            if (size.Value.w > 0)
            {
                officialOnlyThumb = true; // 官方只给 147×200 缩略图，换候选也无用，走 tenhow 兜底
                break;
            }
        }

        // 2) tenhow 镜像兜底（约 1056×1500；JPEG 质量低于官方 ps）
        if (!tenhow.TryGetValue(KeyOf(brand, num), out var entry) || string.IsNullOrEmpty(entry.Asin))
            return new(code, false, officialOnlyThumb ? "DMM 官方仅提供缩略图，且 tenhow 未收录" : "tenhow 未收录此番号", "", null, "竖版");

        var tenhowUrl = $"https://www.tenhow.net/images/{entry.Asin}.jpg";
        var (tenhowBytes, tenhowErr) = await GetWithRetryAsync(http, tenhowUrl, ct);
        if (tenhowBytes == null)
            return new(code, false, "tenhow " + (tenhowErr ?? "下载失败"), "", null, "竖版");

        var tenhowSize = JpegSize(tenhowBytes);
        if (tenhowBytes.Length < 20000 || tenhowSize == null || tenhowSize.Value.w < 600 || tenhowSize.Value.h <= tenhowSize.Value.w)
            return new(code, false, "tenhow 图片无效", "", null, "竖版");

        var writeErr2 = await TryWriteAsync(outPath, tenhowBytes, ct);
        if (writeErr2 != null) return new(code, false, writeErr2, "", null, "竖版");
        return new(code, true, $"{tenhowSize.Value.w}×{tenhowSize.Value.h}", "tenhow 高清", outPath, "竖版");
    }

    private static async Task<string?> TryWriteAsync(string path, byte[] bytes, CancellationToken ct)
    {
        try
        {
            await File.WriteAllBytesAsync(path, bytes, ct);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Error("write " + path, ex);
            return "写入失败：保存目录无权限或不可写，请换一个目录（如程序目录下的 封面下载）";
        }
    }

    private static async Task<DownloadResult> DownloadLandscapeAsync(string code, string brand, string num,
        string? tenhowCid, DownloadOptions opt, HttpClient http, CancellationToken ct)
    {
        string outPath = Path.Combine(opt.OutputDir, code + "-横版.jpg");
        if (!opt.Overwrite && File.Exists(outPath))
            return new(code, true, "已存在，跳过", "本地", outPath, "横版");

        var candidates = BuildLandscapeCandidates(brand, num, tenhowCid);
        int lowW = 0, lowH = 0;

        foreach (var cid in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var url = $"https://awsimgsrc.dmm.co.jp/pics_dig/digital/video/{cid}/{cid}pl.jpg";
            var (bytes, err) = await GetWithRetryAsync(http, url, ct);
            if (bytes == null)
            {
                if (err != "404") AppLog.Write($"HD miss {code} cid={cid} err={err}");
                continue;
            }

            var size = JpegSize(bytes);
            if (size == null)
            {
                AppLog.Write($"HD badjpeg {code} cid={cid} {bytes.Length}B");
                continue;
            }

            if (size.Value.w >= HdMinWidth && size.Value.w > size.Value.h)
            {
                var writeErr = await TryWriteAsync(outPath, bytes, ct);
                if (writeErr != null) return new(code, false, writeErr, "", null, "横版");
                AppLog.Write($"HD {code} cid={cid} {size.Value.w}x{size.Value.h} {bytes.Length}B");
                return new(code, true, $"{size.Value.w}×{size.Value.h}", "DMM 2K 横版", outPath, "横版");
            }

            if (size.Value.w >= 600 && size.Value.w > size.Value.h)
            {
                lowW = size.Value.w; lowH = size.Value.h;
                break; // cid 命中，但 DMM 只给到低清版，换候选也无用
            }
        }

        if (lowW > 0)
            return new(code, false, $"无 2K 高清横版（仅 {lowW}×{lowH}）", "", null, "横版");
        return new(code, false, "未找到 DMM 高清横版", "", null, "横版");
    }

    /// <summary>为番号生成 DMM digital content id 候选（按命中概率排序、去重）。</summary>
    public static List<string> BuildLandscapeCandidates(string brand, string num, string? tenhowCid)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? v)
        {
            if (string.IsNullOrWhiteSpace(v)) return;
            v = v.Trim().ToLowerInvariant();
            if (!CidRx.IsMatch(v)) return;
            if (seen.Add(v)) result.Add(v);
        }

        // 1) tenhow_map 里的 cid 是最准的线索（把尾部数字补到 5 位基本就是 DMM digital cid）
        if (!string.IsNullOrEmpty(tenhowCid))
        {
            var m = TailDigitsRx.Match(tenhowCid.Trim().ToLowerInvariant());
            if (m.Success && m.Groups[2].Value.Length < 5)
                Add(m.Groups[1].Value + m.Groups[2].Value.PadLeft(5, '0'));
            Add(tenhowCid);
        }

        // 2) 番号系列自己的前缀（如 DLDSS → 1dldss00552），再轮询常见前缀
        var series = brand.ToLowerInvariant();
        var digits = num.TrimStart('0');
        if (digits.Length == 0) digits = "0";
        var padded = digits.PadLeft(5, '0');
        var baseCid = series + padded;

        if (SeriesPrefix.TryGetValue(series, out var pref) && pref.Length > 0) Add(pref + baseCid);
        if (ExtraPrefixes.TryGetValue(series, out var extra))
            foreach (var p in extra) Add(p + baseCid);

        foreach (var p in CommonPrefixes) Add(p + baseCid);
        Add(series + digits);

        return result;
    }

    private static async Task<(byte[]? bytes, string? error)> GetWithRetryAsync(HttpClient http, string url, CancellationToken ct)
    {
        string last = "超时";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseContentRead, cts.Token);
                if (resp.StatusCode == HttpStatusCode.NotFound) return (null, "404");
                if (!resp.IsSuccessStatusCode) { last = $"HTTP {(int)resp.StatusCode}"; }
                else
                {
                    var finalUri = resp.RequestMessage?.RequestUri?.ToString() ?? "";
                    if (finalUri.Contains("noimage", StringComparison.OrdinalIgnoreCase)) return (null, "占位图");
                    var bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token);
                    return (bytes, null);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (TaskCanceledException)
            {
                last = "超时";
            }
            catch (Exception ex)
            {
                last = ex.GetBaseException().Message;
            }
            if (attempt < 2)
            {
                try { await Task.Delay(350 * (attempt + 1), ct); } catch (OperationCanceledException) { throw; }
            }
        }
        return (null, last);
    }

    // 从 JPEG 头部读取宽高（SOF 段）
    public static (int w, int h)? JpegSize(byte[] b)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return null;
        int i = 2;
        while (i + 9 < b.Length)
        {
            if (b[i] != 0xFF) { i++; continue; }
            byte m = b[i + 1];
            if (m == 0xFF) { i++; continue; }
            if (m == 0xD8 || m == 0x01 || (m >= 0xD0 && m <= 0xD7)) { i += 2; continue; }
            if (i + 4 > b.Length) return null;
            int len = (b[i + 2] << 8) | b[i + 3];
            if (len < 2) return null;
            if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
            {
                if (i + 9 > b.Length) return null;
                int h = (b[i + 5] << 8) | b[i + 6];
                int w = (b[i + 7] << 8) | b[i + 8];
                return (w, h);
            }
            i += 2 + len;
        }
        return null;
    }
}

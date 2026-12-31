using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MyDesktopWife.Models;

namespace MyDesktopWife.Services;

public sealed record WallpaperNamingResult(string Name, bool UsedAi, string? Detail = null);

public sealed class WallpaperNamingService
{
    private const string InteractionsEndpoint = "https://generativelanguage.googleapis.com/v1/interactions";
    private const string PrimaryModel = "gemini-3.5-flash-lite";
    private const string FallbackModel = "gemini-helium";
    private const int MaxTitleLength = 42;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly Regex UuidRegex = new(
        @"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$",
        RegexOptions.Compiled);

    private static readonly Regex PureHexRegex = new(
        @"^[0-9a-fA-F]{10,}$",
        RegexOptions.Compiled);

    private static readonly Regex ResolutionRegex = new(
        @"^\d{3,4}x\d{3,4}$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex AutoCameraPrefixRegex = new(
        @"^(img|dsc|pxl|screenshot|wallhaven|wp|image|wallpaper|untitled|photo|pic|video|clip|file)([-_.\s]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CamelBoundaryRegex = new(
        @"(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])",
        RegexOptions.Compiled);

    private static readonly Regex MultiSpaceRegex = new(@"\s+", RegexOptions.Compiled);

    private static readonly Regex SeparatorRegex = new(@"[_\-.\s]+", RegexOptions.Compiled);

    private static readonly HashSet<string> NoiseTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "4k", "2k", "8k", "hd", "uhd", "fhd", "qhd",
        "720p", "1080p", "1440p", "2160p", "4320p",
        "ori", "orig", "original", "final", "copy", "edit",
        "v1", "v2", "v3", "s", "q", "n", "jpg", "jpeg", "png", "webp", "mp4", "webm"
    };

    private static readonly string[] RefusalPhrases =
    {
        "tôi không thể", "xin lỗi", "không thể",
        "sorry", "i cannot", "cannot", "inappropriate", "policy"
    };

    private static string ResolveApiKey(WallpaperConfig wp)
    {
        var configured = (wp.GeminiApiKey ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        return (Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? "").Trim();
    }

    public bool HasApiKey(WallpaperConfig wp) => !string.IsNullOrWhiteSpace(ResolveApiKey(wp));

    public string GenerateOfflineName(
        string? originalOrCurrentName,
        string? imageOrThumbPath,
        bool isVideo,
        IEnumerable<string>? existingNames = null)
    {
        var cleaned = TryCleanMeaningfulName(originalOrCurrentName);
        if (!string.IsNullOrWhiteSpace(cleaned))
        {
            return EnsureUniqueName(cleaned, existingNames);
        }

        var moodName = ClassifyMoodFromImage(imageOrThumbPath, isVideo);
        return EnsureUniqueName(moodName, existingNames);
    }

    public async Task<WallpaperNamingResult> SuggestThemeNameAsync(
        WallpaperGalleryItem item,
        string? originalFileNameHint,
        string? thumbOrImagePath,
        WallpaperConfig wp,
        IEnumerable<string>? existingNames = null,
        CancellationToken ct = default)
    {
        var offlineName = GenerateOfflineName(originalFileNameHint, thumbOrImagePath, item.IsVideo, existingNames);
        var apiKey = ResolveApiKey(wp);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new WallpaperNamingResult(offlineName, UsedAi: false, Detail: "no_key");
        }

        var jpegBytes = LoadThumbnailJpegBytes(thumbOrImagePath, item.IsVideo);
        if (jpegBytes == null || jpegBytes.Length == 0)
        {
            return new WallpaperNamingResult(offlineName, UsedAi: false, Detail: "no_image");
        }

        var prompt =
            "Đặt một tên ngắn gọn, tự nhiên, giàu hình ảnh bằng tiếng Việt (từ 2 đến 5 từ) mô tả chủ đề, bối cảnh hoặc nhân vật chính của hình nền này (ví dụ: 'Đêm Trăng Tuyết Rơi', 'Suối Nước Nóng Mùa Đông', 'Tessa Naraka Kiếm Khách'). Chỉ trả về đúng tên đó, không dấu ngoặc kép, không giải thích, không dấu chấm cuối.";

        var hint = TryCleanMeaningfulName(originalFileNameHint);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            prompt += $"\nGợi ý từ tên file gốc: \"{hint}\"";
        }

        var b64 = Convert.ToBase64String(jpegBytes);
        var attempt = await CallGeminiInteractionsAsync(PrimaryModel, apiKey, prompt, b64, ct);

        if (!attempt.Success && attempt.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            attempt = await CallGeminiInteractionsAsync(FallbackModel, apiKey, prompt, b64, ct);
        }

        if (!attempt.Success)
        {
            if (attempt.Detail is "invalid_key" or "rate_limit" or "filtered")
                return new WallpaperNamingResult(offlineName, UsedAi: false, Detail: attempt.Detail);

            return new WallpaperNamingResult(offlineName, UsedAi: false, Detail: attempt.Detail ?? "error");
        }

        var sanitized = SanitizeAiTitle(attempt.RawText);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return new WallpaperNamingResult(offlineName, UsedAi: false, Detail: "filtered");
        }

        return new WallpaperNamingResult(EnsureUniqueName(sanitized, existingNames), UsedAi: true);
    }

    private readonly record struct GeminiCallResult(
        bool Success,
        string? RawText,
        HttpStatusCode? StatusCode,
        string? Detail);

    private static async Task<GeminiCallResult> CallGeminiInteractionsAsync(
        string model,
        string apiKey,
        string prompt,
        string base64Jpeg,
        CancellationToken ct)
    {
        try
        {
            var payload = new
            {
                model,
                store = false,
                input = new object[]
                {
                    new { type = "text", text = prompt },
                    new { type = "image", data = base64Jpeg, mime_type = "image/jpeg" }
                }
            };

            var json = JsonSerializer.Serialize(payload);
            using var req = new HttpRequestMessage(HttpMethod.Post, InteractionsEndpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);

            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    || body.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase)
                    || body.Contains("API key not valid", StringComparison.OrdinalIgnoreCase))
                    return new GeminiCallResult(false, null, resp.StatusCode, "invalid_key");
                if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                    return new GeminiCallResult(false, null, resp.StatusCode, "rate_limit");

                LogSoftError($"Gemini HTTP {(int)resp.StatusCode} ({model}): {Truncate(body, 220)}");
                return new GeminiCallResult(false, null, resp.StatusCode, $"http_{(int)resp.StatusCode}");
            }

            var extracted = ExtractOutputText(body);
            if (string.IsNullOrWhiteSpace(extracted))
                return new GeminiCallResult(false, null, resp.StatusCode, "filtered");

            return new GeminiCallResult(true, extracted, resp.StatusCode, null);
        }
        catch (OperationCanceledException)
        {
            return new GeminiCallResult(false, null, null, "timeout");
        }
        catch (Exception ex)
        {
            LogSoftError($"Gemini request failed ({model}): {ex.Message}");
            return new GeminiCallResult(false, null, null, "error");
        }
    }

    private static string? ExtractOutputText(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
                return null;

            var sb = new StringBuilder();
            foreach (var step in steps.EnumerateArray())
            {
                if (step.ValueKind != JsonValueKind.Object) continue;
                if (!step.TryGetProperty("type", out var st) || !string.Equals(st.GetString(), "model_output", StringComparison.Ordinal))
                    continue;
                if (!step.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var item in content.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (!item.TryGetProperty("type", out var ctEl) || !string.Equals(ctEl.GetString(), "text", StringComparison.Ordinal))
                        continue;
                    if (item.TryGetProperty("text", out var textEl))
                    {
                        var t = textEl.GetString();
                        if (!string.IsNullOrWhiteSpace(t))
                        {
                            if (sb.Length > 0) sb.Append(' ');
                            sb.Append(t.Trim());
                        }
                    }
                }
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? SanitizeAiTitle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var firstLine = raw
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0);
        if (string.IsNullOrWhiteSpace(firstLine)) return null;

        var clean = firstLine.Trim('"', '\'', '`', '*', '-', '•', '#', ' ', '\t', '“', '”', '‘', '’');
        clean = clean.TrimEnd('.', '!', ':', ';', ',');
        clean = MultiSpaceRegex.Replace(clean, " ").Trim();

        if (clean.Length < 2) return null;

        var lower = clean.ToLowerInvariant();
        foreach (var phrase in RefusalPhrases)
        {
            if (lower.Contains(phrase, StringComparison.Ordinal))
                return null;
        }

        if (clean.Length > MaxTitleLength)
        {
            var cut = clean[..MaxTitleLength];
            var lastSpace = cut.LastIndexOf(' ');
            clean = (lastSpace >= 12 ? cut[..lastSpace] : cut).Trim();
        }

        return clean.Length >= 2 ? clean : null;
    }

    public static string? TryCleanMeaningfulName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return null;

        var name = Path.GetFileNameWithoutExtension(rawName.Trim());
        if (string.IsNullOrWhiteSpace(name)) name = rawName.Trim();
        name = name.Trim('_', '-', '.', ' ');
        if (name.Length < 3) return null;

        // Reject UUIDs and pure hex hashes
        if (UuidRegex.IsMatch(name)) return null;
        var compact = name.Replace("-", "").Replace("_", "").Replace(" ", "");
        if (PureHexRegex.IsMatch(compact)) return null;

        // Reject camera / screenshot / wallhaven / generic auto names
        if (AutoCameraPrefixRegex.IsMatch(name)) return null;

        // Reject single-token Twitter/X style media IDs (e.g. HaTDk5za8AAEmBQ, HaUI78IaQAEvJmr)
        var rawParts = SeparatorRegex.Split(name).Where(p => p.Length > 0).ToArray();
        if (rawParts.Length == 0) return null;

        if (LooksLikeRandomMediaId(name, rawParts))
            return null;

        var words = new List<string>();
        foreach (var rawPart in rawParts)
        {
            if (NoiseTokens.Contains(rawPart)) continue;
            if (ResolutionRegex.IsMatch(rawPart)) continue;
            if (rawPart.All(char.IsDigit)) continue;
            if (IsHashLikeToken(rawPart)) continue;

            // Split CamelCase words (WinterOnsen -> Winter Onsen)
            var camelSplit = CamelBoundaryRegex.Replace(rawPart, " ");
            foreach (var w in camelSplit.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (NoiseTokens.Contains(w)) continue;
                if (ResolutionRegex.IsMatch(w)) continue;
                if (w.All(char.IsDigit)) continue;
                if (w.Length <= 1) continue;
                if (IsHashLikeToken(w)) continue;

                // Require alphabetic content (allow Unicode Vietnamese letters too)
                if (!w.Any(char.IsLetter)) continue;
                if (w.Any(c => !char.IsLetter(c) && !char.IsDigit(c))) continue;
                if (w.Any(char.IsDigit) && w.Length >= 5) continue;

                words.Add(TitleCaseToken(w));
            }
        }

        if (words.Count == 0) return null;

        int totalLetters = words.Sum(w => w.Count(char.IsLetter));
        bool hasRealWord = words.Any(w => w.Count(char.IsLetter) >= 3);
        if (totalLetters < 4 || !hasRealWord) return null;

        var result = string.Join(" ", words.Take(4));
        if (result.Length > 40)
        {
            var cut = result[..40];
            var lastSpace = cut.LastIndexOf(' ');
            result = (lastSpace >= 8 ? cut[..lastSpace] : cut).Trim();
        }

        return result.Length >= 3 ? result : null;
    }

    private static bool LooksLikeRandomMediaId(string fullName, string[] rawParts)
    {
        // All parts are digits or 1-letter suffixes (Facebook: 558951207_1192014539627646_2085932830973015884_n)
        if (rawParts.All(p => p.All(char.IsDigit) || p.Length == 1))
            return true;

        // Mostly digits across whole name
        int digitCount = fullName.Count(char.IsDigit);
        int letterCount = fullName.Count(char.IsLetter);
        if (digitCount > letterCount && letterCount <= 4)
            return true;

        // Twitter/X media ID: e.g. HaTDk5za8AAEmBQ (10-20 chars, mixed case + digits, high entropy)
        if (rawParts.Length == 1)
        {
            var tok = rawParts[0];
            if (tok.Length is >= 9 and <= 24 && tok.Any(char.IsDigit) && tok.Any(char.IsUpper) && tok.Any(char.IsLower))
            {
                if (CountCaseTransitions(tok) >= 2)
                    return true;
            }
        }

        // Twitter/X split by hyphen/underscore: e.g. HaWKH0-bsAAXLCA
        if (rawParts.Length == 2 && rawParts.All(p => p.Length >= 5 && p.Length <= 14))
        {
            int transitions = rawParts.Sum(CountCaseTransitions);
            bool hasAllUpperChunk = rawParts.Any(p => p.Length >= 5 && p.Count(char.IsUpper) >= 4 && p.Count(char.IsLower) >= 1);
            bool hasDigitsAndMixed = rawParts.Any(p => p.Any(char.IsDigit) && p.Any(char.IsUpper) && p.Any(char.IsLower));
            if ((hasDigitsAndMixed && hasAllUpperChunk) || (transitions >= 4 && rawParts.Any(p => p.Any(char.IsDigit))))
                return true;
        }

        // Any long raw hex hash segment (like _0143681bca31ca601aaed8cef49335f0b9fa4812-3840x2160-...)
        if (rawParts.Any(p => p.Length >= 16 && PureHexRegex.IsMatch(p)))
            return true;

        return false;
    }

    private static bool IsHashLikeToken(string tok)
    {
        if (tok.Length >= 12 && PureHexRegex.IsMatch(tok)) return true;
        if (tok.Length >= 8 && tok.Any(char.IsDigit) && tok.Any(char.IsLetter) && tok.All(IsHexChar)) return true;
        if (tok.Length >= 9 && tok.Any(char.IsDigit) && CountCaseTransitions(tok) >= 2) return true;
        if (tok.Length >= 7 && tok.Count(char.IsUpper) >= 4 && tok.Any(char.IsLower)) return true;
        return false;
    }

    private static bool IsHexChar(char c)
        => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static int CountCaseTransitions(string s)
    {
        int count = 0;
        int prev = 0; // 1 = upper, -1 = lower
        foreach (var c in s)
        {
            int cur = char.IsUpper(c) ? 1 : (char.IsLower(c) ? -1 : 0);
            if (cur != 0 && prev != 0 && cur != prev) count++;
            if (cur != 0) prev = cur;
        }
        return count;
    }

    private static string TitleCaseToken(string token)
    {
        if (token.Length == 0) return token;
        // Preserve already-Vietnamese/mixed proper words nicely
        if (token.Any(c => c > 127))
        {
            return char.ToUpper(token[0], CultureInfo.GetCultureInfo("vi-VN")) + token[1..];
        }
        return char.ToUpperInvariant(token[0]) + token[1..].ToLowerInvariant();
    }

    private static string ClassifyMoodFromImage(string? imageOrThumbPath, bool isVideo)
    {
        if (string.IsNullOrWhiteSpace(imageOrThumbPath) || !File.Exists(imageOrThumbPath))
        {
            return isVideo ? "Hình Nền Động" : "Hình Nền Mới";
        }

        try
        {
            using var fs = new FileStream(imageOrThumbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var img = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: false);
            using var bmp = new Bitmap(40, 40, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(img, 0, 0, 40, 40);
            }

            var bins = new double[24];
            double totalL = 0;
            double totalS = 0;
            int pxCount = 0;

            for (int y = 0; y < 40; y++)
            {
                for (int x = 0; x < 40; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    RgbToHsl(c.R, c.G, c.B, out double h, out double s, out double l);
                    totalL += l;
                    totalS += s;
                    pxCount++;

                    if (l < 0.08 || l > 0.94 || s < 0.14) continue;
                    double w = Math.Max(0.05, s * Math.Max(0.15, 1.0 - Math.Abs(l - 0.52) * 1.45));
                    int idx = ((int)Math.Floor(h / 15.0)) % 24;
                    if (idx < 0) idx += 24;
                    bins[idx] += w;
                }
            }

            double avgL = pxCount > 0 ? totalL / pxCount : 0.45;
            double avgS = pxCount > 0 ? totalS / pxCount : 0.25;
            bool isDark = avgL < 0.36;
            bool isBright = avgL > 0.59;
            bool isSoft = avgS < 0.22;

            int bestBin = 0;
            double bestW = -1;
            for (int i = 0; i < 24; i++)
            {
                if (bins[i] > bestW)
                {
                    bestW = bins[i];
                    bestBin = i;
                }
            }

            // Also find a distinct secondary hue bin (>= 45° away) to differentiate similar palettes offline
            int secondBin = -1;
            double secondW = -1;
            for (int i = 0; i < 24; i++)
            {
                int diff = Math.Abs(i - bestBin);
                if (Math.Min(diff, 24 - diff) < 3) continue;
                if (bins[i] > secondW)
                {
                    secondW = bins[i];
                    secondBin = i;
                }
            }

            if (avgS < 0.11 || bestW < 1.2)
            {
                if (isDark) return "Đêm Đơn Sắc";
                if (isBright) return "Sáng Tối Giản";
                return "Trắng Đen Nghệ Thuật";
            }

            double hue = bestBin * 15.0 + 7.5;
            bool hasStrongSecond = secondBin >= 0 && secondW >= bestW * 0.42;
            string secondHint = hasStrongSecond ? HueShortTag(secondBin * 15.0 + 7.5) : "";

            string baseName;
            if (hue < 18 || hue >= 348)
            {
                if (isDark) baseName = isSoft ? "Đêm Trầm Ánh Đỏ" : "Đêm Đỏ Huyền Bí";
                else if (isBright) baseName = isSoft ? "Sắc Phấn Ấm Nhẹ" : "Sắc Đỏ Rực Rỡ";
                else baseName = isSoft ? "Ánh Ấm Dịu Nhẹ" : "Sắc Đỏ Rực Ấm";
            }
            else if (hue < 44)
            {
                if (isDark) baseName = "Ánh Đèn Đêm Ấm";
                else if (isBright) baseName = isSoft ? "Nắng Đào Dịu Nhẹ" : "Hoàng Hôn Rực Rỡ";
                else baseName = isSoft ? "Sắc Be Ấm Áp" : "Chiều Hoàng Hôn";
            }
            else if (hue < 72)
            {
                baseName = isDark ? "Đêm Ánh Vàng" : (isBright ? "Nắng Vàng Rực Rỡ" : "Ánh Nắng Ấm");
            }
            else if (hue < 155)
            {
                baseName = isDark ? "Rừng Đêm Huyền Bí" : (isBright ? "Sắc Xanh Thiên Nhiên" : "Thiên Nhiên Xanh Mát");
            }
            else if (hue < 200)
            {
                baseName = isDark ? "Đêm Xanh Ngọc" : (isBright ? "Băng Tuyết Trong Xanh" : "Xanh Ngọc Dịu Mát");
            }
            else if (hue < 250)
            {
                baseName = isDark ? "Đêm Xanh Thẳm" : (isBright ? "Bầu Trời Xanh Thẳm" : "Xanh Biển Êm Dịu");
            }
            else if (hue < 295)
            {
                baseName = isDark ? "Đêm Tím Huyền Ảo" : (isBright ? "Tím Mộng Mơ" : "Ánh Tím Neon");
            }
            else
            {
                if (isDark) baseName = "Đêm Hồng Phấn";
                else if (isBright) baseName = isSoft ? "Hồng Pastel Dịu" : "Sắc Hồng Tươi Sáng";
                else baseName = isSoft ? "Hồng Sương Mờ" : "Sắc Hồng Mộng Mơ";
            }

            if (!string.IsNullOrEmpty(secondHint) && !baseName.Contains(secondHint, StringComparison.OrdinalIgnoreCase))
            {
                return $"{baseName} {secondHint}";
            }
            return baseName;
        }
        catch
        {
            return isVideo ? "Hình Nền Động" : "Hình Nền Mới";
        }
    }

    private static string HueShortTag(double hue)
    {
        if (hue < 18 || hue >= 348) return "Đỏ";
        if (hue < 44) return "Cam";
        if (hue < 72) return "Vàng";
        if (hue < 155) return "Lục";
        if (hue < 200) return "Ngọc";
        if (hue < 250) return "Lam";
        if (hue < 295) return "Tím";
        return "Hồng";
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) / 2.0;
        if (Math.Abs(max - min) < 0.0001)
        {
            h = 0;
            s = 0;
            return;
        }
        double d = max - min;
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == r) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) * 60.0;
        else if (max == g) h = ((b - r) / d + 2.0) * 60.0;
        else h = ((r - g) / d + 4.0) * 60.0;
    }

    private static string EnsureUniqueName(string candidate, IEnumerable<string>? existingNames)
    {
        if (existingNames == null) return candidate;
        var set = new HashSet<string>(
            existingNames.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()),
            StringComparer.OrdinalIgnoreCase);
        if (!set.Contains(candidate)) return candidate;

        for (int i = 2; i < 999; i++)
        {
            var numbered = $"{candidate} {i}";
            if (!set.Contains(numbered)) return numbered;
        }
        return candidate;
    }

    private static byte[]? LoadThumbnailJpegBytes(string? thumbOrImagePath, bool isVideo)
    {
        if (string.IsNullOrWhiteSpace(thumbOrImagePath) || !File.Exists(thumbOrImagePath))
            return null;

        try
        {
            var ext = Path.GetExtension(thumbOrImagePath).ToLowerInvariant();
            if (ext is ".jpg" or ".jpeg")
            {
                var fi = new FileInfo(thumbOrImagePath);
                if (fi.Length > 0 && fi.Length <= 512 * 1024)
                    return File.ReadAllBytes(thumbOrImagePath);
            }

            if (isVideo) return null;

            using var fs = new FileStream(thumbOrImagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var srcImg = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: true);
            ConfigService.ApplyExifOrientation(srcImg);
            const int maxW = 480;
            const int maxH = 300;
            double ratio = Math.Min(maxW / (double)Math.Max(1, srcImg.Width), maxH / (double)Math.Max(1, srcImg.Height));
            if (ratio > 1.0) ratio = 1.0;
            int tw = Math.Max(2, (int)Math.Round(srcImg.Width * ratio));
            int th = Math.Max(2, (int)Math.Round(srcImg.Height * ratio));

            using var bmp = new Bitmap(tw, th, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Black);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(srcImg, 0, 0, tw, th);
            }

            using var ms = new MemoryStream();
            var jpegCodec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            if (jpegCodec != null)
            {
                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 82L);
                bmp.Save(ms, jpegCodec, ep);
            }
            else
            {
                bmp.Save(ms, ImageFormat.Jpeg);
            }
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static string Truncate(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= max ? s : s[..max] + "...";
    }

    private static void LogSoftError(string msg)
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "Data");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}");
        }
        catch { }
    }
}

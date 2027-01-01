using System.Text.Json.Nodes;
using Android.Content;

namespace March7thHoney.AndroidApp.Services;

/// <summary>
///     Metadata for a quick-access bookmark in the floating browser overlay.
/// </summary>
public sealed record FloatingBookmark(
    string Label,
    string Url,
    bool IsPreset,
    bool SupportsFileImport);

/// <summary>
///     Manages built-in and user-saved bookmarks, URL normalization, and file-import host detection
///     for <see cref="FloatingBrowserService" />.
/// </summary>
public static class FloatingBrowserBookmarks
{
    public const string DefaultUrl = "https://srtools.punklorde.org";

    private const string PrefsName = "m7_floating_browser";
    private const string KeyCustomBookmarks = "custom_bookmarks_json";
    private const string KeyLastUrl = "last_url";
    private const string KeyOpacity = "overlay_opacity";
    private const string KeyWindowWidth = "window_width_px";
    private const string KeyWindowHeight = "window_height_px";
    private const string KeyButtonSize = "button_size_preset";
    private const int MaxCustomBookmarks = 20;

    public const int ButtonSizeSmall = 0;
    public const int ButtonSizeMedium = 1;
    public const int ButtonSizeLarge = 2;
    public const int ButtonSizeExtraLarge = 3;
    public const int DefaultButtonSizePreset = ButtonSizeMedium;

    private static readonly string[] KnownImportHosts =
    [
        "srtools.punklorde.org",
        "punklorde.org",
        "srtoos.fun",
        "enka.network",
        "fribbels.github.io"
    ];

    public static List<FloatingBookmark> GetPresetBookmarks(int localPort)
    {
        var port = localPort > 0 ? localPort : 21000;
        return
        [
            new FloatingBookmark("SRTools", DefaultUrl, true, true),
            new FloatingBookmark("Firefly", "https://www.srtoos.fun", true, true),
            new FloatingBookmark("Player", $"http://127.0.0.1:{port}/player/index.html", true, true),
            new FloatingBookmark("Admin", $"http://127.0.0.1:{port}/admin/index.html", true, true)
        ];
    }

    public static List<FloatingBookmark> GetAllBookmarks(Context context, int localPort)
    {
        var list = GetPresetBookmarks(localPort);
        list.AddRange(LoadCustomBookmarks(context));
        return list;
    }

    public static List<FloatingBookmark> LoadCustomBookmarks(Context context)
    {
        var result = new List<FloatingBookmark>();
        try
        {
            var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
            var raw = prefs?.GetString(KeyCustomBookmarks, null);
            if (string.IsNullOrWhiteSpace(raw)) return result;

            if (JsonNode.Parse(raw) is not JsonArray arr) return result;
            foreach (var item in arr)
            {
                if (item is not JsonObject obj) continue;
                var label = obj["label"]?.GetValue<string>()?.Trim();
                var url = NormalizeUrl(obj["url"]?.GetValue<string>());
                if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(url)) continue;
                result.Add(new FloatingBookmark(label, url, false, IsFileImportSupportedHost(url)));
            }
        }
        catch
        {
            // Ignore malformed preferences and return what was parsed.
        }
        return result;
    }

    public static bool SaveCustomBookmark(Context context, string label, string url)
    {
        var normalized = NormalizeUrl(url);
        if (string.IsNullOrWhiteSpace(normalized)) return false;

        var trimmedLabel = (label ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmedLabel))
            trimmedLabel = GetDisplayHost(normalized);
        if (trimmedLabel.Length > 24)
            trimmedLabel = trimmedLabel[..24];

        var customs = LoadCustomBookmarks(context);
        customs.RemoveAll(b => string.Equals(b.Url, normalized, StringComparison.OrdinalIgnoreCase));
        customs.Insert(0, new FloatingBookmark(trimmedLabel, normalized, false, IsFileImportSupportedHost(normalized)));
        if (customs.Count > MaxCustomBookmarks)
            customs.RemoveRange(MaxCustomBookmarks, customs.Count - MaxCustomBookmarks);

        PersistCustomBookmarks(context, customs);
        return true;
    }

    public static void RemoveCustomBookmark(Context context, string url)
    {
        var customs = LoadCustomBookmarks(context);
        var removed = customs.RemoveAll(b => string.Equals(b.Url, url, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
            PersistCustomBookmarks(context, customs);
    }

    public static bool IsCustomBookmark(Context context, string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return LoadCustomBookmarks(context)
            .Any(b => string.Equals(b.Url, url.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static void PersistCustomBookmarks(Context context, List<FloatingBookmark> customs)
    {
        var arr = new JsonArray();
        foreach (var bm in customs)
        {
            arr.Add(new JsonObject
            {
                ["label"] = bm.Label,
                ["url"] = bm.Url
            });
        }

        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        prefs?.Edit()?.PutString(KeyCustomBookmarks, arr.ToJsonString())?.Apply();
    }

    public static string GetLastUrl(Context context)
    {
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        var saved = prefs?.GetString(KeyLastUrl, null);
        return NormalizeUrl(saved) ?? DefaultUrl;
    }

    public static void SetLastUrl(Context context, string? url)
    {
        var normalized = NormalizeUrl(url);
        if (string.IsNullOrWhiteSpace(normalized)) return;
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        prefs?.Edit()?.PutString(KeyLastUrl, normalized)?.Apply();
    }

    public static float GetOverlayOpacity(Context context)
    {
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        var value = prefs?.GetFloat(KeyOpacity, 1.0f) ?? 1.0f;
        return Math.Clamp(value, 0.55f, 1.0f);
    }

    public static void SetOverlayOpacity(Context context, float opacity)
    {
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        prefs?.Edit()?.PutFloat(KeyOpacity, Math.Clamp(opacity, 0.55f, 1.0f))?.Apply();
    }

    public static (int WidthPx, int HeightPx) GetSavedWindowSize(Context context)
    {
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        return (prefs?.GetInt(KeyWindowWidth, 0) ?? 0, prefs?.GetInt(KeyWindowHeight, 0) ?? 0);
    }

    public static void SetSavedWindowSize(Context context, int widthPx, int heightPx)
    {
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        prefs?.Edit()
            ?.PutInt(KeyWindowWidth, widthPx)
            ?.PutInt(KeyWindowHeight, heightPx)
            ?.Apply();
    }

    public static int GetButtonSizePreset(Context context)
    {
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        var preset = prefs?.GetInt(KeyButtonSize, DefaultButtonSizePreset) ?? DefaultButtonSizePreset;
        return Math.Clamp(preset, ButtonSizeSmall, ButtonSizeExtraLarge);
    }

    public static void SetButtonSizePreset(Context context, int preset)
    {
        var clamped = Math.Clamp(preset, ButtonSizeSmall, ButtonSizeExtraLarge);
        var prefs = context.GetSharedPreferences(PrefsName, FileCreationMode.Private);
        prefs?.Edit()?.PutInt(KeyButtonSize, clamped)?.Apply();
    }

    public static (string ShortLabel, string FullLabel, int IconDp, int BubbleDp, int DotDp, float IconTextSp, float PillTextSp, int PillPadXDp, int PillPadYDp) GetButtonSizeSpec(int preset) =>
        Math.Clamp(preset, ButtonSizeSmall, ButtonSizeExtraLarge) switch
        {
            ButtonSizeSmall => ("S", "Small", 24, 46, 9, 11f, 9.5f, 9, 4),
            ButtonSizeLarge => ("L", "Large", 34, 66, 12, 14f, 11.5f, 14, 6),
            ButtonSizeExtraLarge => ("XL", "XL", 40, 76, 14, 15.5f, 12.5f, 16, 7),
            _ => ("M", "Medium", 28, 56, 10, 12.5f, 10.5f, 12, 5)
        };

    /// <summary>
    ///     Validates and normalizes user-entered URLs. Only http:// and https:// schemes are permitted.
    /// </summary>
    public static string? NormalizeUrl(string? raw)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return null;

        // Block unsafe schemes explicitly before trying to add a default scheme.
        if (trimmed.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("content:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            var lower = trimmed.ToLowerInvariant();
            var isLocalHost = lower.StartsWith("localhost", StringComparison.Ordinal) ||
                              lower.StartsWith("127.0.0.1", StringComparison.Ordinal) ||
                              lower.StartsWith("10.", StringComparison.Ordinal) ||
                              lower.StartsWith("192.168.", StringComparison.Ordinal);
            trimmed = isLocalHost ? $"http://{trimmed}" : $"https://{trimmed}";
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrWhiteSpace(uri.Host)) return null;
        return uri.AbsoluteUri;
    }

    public static string GetDisplayHost(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            return uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        return "browser";
    }

    /// <summary>
    ///     Returns true for known SRTools / HSR tool hosts and local server addresses where file import is supported.
    /// </summary>
    public static bool IsFileImportSupportedHost(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        var host = uri.Host.ToLowerInvariant();
        if (host is "127.0.0.1" or "localhost" or "10.0.2.2") return true;
        if (host.StartsWith("192.168.", StringComparison.Ordinal) || host.StartsWith("10.", StringComparison.Ordinal))
            return true;
        if (host.Contains("srtools", StringComparison.Ordinal) || host.Contains("srtoos", StringComparison.Ordinal))
            return true;

        foreach (var known in KnownImportHosts)
        {
            if (host == known || host.EndsWith("." + known, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>
    ///     Converts HTML accept attributes (e.g. ".json", "image/*") into Android MIME types.
    ///     Includes application/octet-stream when JSON/text files are requested because Android document providers
    ///     frequently report .json files as octet-stream.
    /// </summary>
    public static string[] BuildAcceptMimeTypes(string[]? acceptTypes)
    {
        if (acceptTypes == null || acceptTypes.Length == 0)
            return [];

        var result = new List<string>();
        var includeOctetStream = false;

        foreach (var rawEntry in acceptTypes)
        {
            if (string.IsNullOrWhiteSpace(rawEntry)) continue;
            foreach (var part in rawEntry.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var token = part.ToLowerInvariant();
                if (token == "*/*")
                    return [];

                string mapped;
                if (token.Contains('/'))
                {
                    mapped = token;
                    if (token is "application/json" or "text/plain")
                        includeOctetStream = true;
                }
                else
                {
                    mapped = token switch
                    {
                        ".json" => "application/json",
                        ".txt" or ".log" or ".csv" => "text/plain",
                        ".xml" => "text/xml",
                        ".png" => "image/png",
                        ".jpg" or ".jpeg" => "image/jpeg",
                        ".webp" => "image/webp",
                        ".gif" => "image/gif",
                        ".zip" => "application/zip",
                        ".bin" => "application/octet-stream",
                        _ => "*/*"
                    };
                    if (mapped == "*/*")
                        return [];
                    if (token is ".json" or ".txt" or ".log" or ".csv" or ".bin")
                        includeOctetStream = true;
                }

                if (!result.Contains(mapped, StringComparer.OrdinalIgnoreCase))
                    result.Add(mapped);
            }
        }

        if (includeOctetStream && !result.Contains("application/octet-stream", StringComparer.OrdinalIgnoreCase))
            result.Add("application/octet-stream");
        if (includeOctetStream && !result.Contains("text/plain", StringComparer.OrdinalIgnoreCase))
            result.Add("text/plain");

        return [.. result];
    }

    public static string SanitizeFileName(string? rawName, string fallback = "export.json")
    {
        var name = (rawName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name)) return fallback;

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new char[name.Length];
        for (var i = 0; i < name.Length; i++)
        {
            var ch = name[i];
            cleaned[i] = (ch is '/' or '\\' || Array.IndexOf(invalid, ch) >= 0) ? '_' : ch;
        }

        var result = new string(cleaned).Trim('.', ' ');
        if (string.IsNullOrEmpty(result)) return fallback;
        return result.Length > 120 ? result[^120..] : result;
    }
}

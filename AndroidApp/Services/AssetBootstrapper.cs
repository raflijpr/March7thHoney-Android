using System.Net.Http;
using System.Text.Json;
using Android.Content;
using Android.Content.Res;
using March7thHoney.Configuration;
using March7thHoney.Util;

namespace March7thHoney.AndroidApp.Services;

public static class AssetBootstrapper
{
    public static string GetWorkDirectory(Context context)
    {
        var baseDir = context.GetExternalFilesDir(null)?.AbsolutePath
                      ?? context.FilesDir?.AbsolutePath
                      ?? context.DataDir!.AbsolutePath;
        return Path.Combine(baseDir, "March7thHoney");
    }

    public static Task<string> EnsureConfigExtractedAsync(Context context)
    {
        return Task.Run(() =>
        {
            var workDir = GetWorkDirectory(context);
            Directory.CreateDirectory(workDir);
            CopyAssetTreeIfMissing(context.Assets!, "Config", workDir);
            EnsureDefaultConfigExists(workDir);
            return workDir;
        });
    }

    private static void CopyAssetTreeIfMissing(AssetManager assets, string assetPath, string workDir)
    {
        var children = assets.List(assetPath);
        if (children == null || children.Length == 0)
        {
            var destPath = Path.Combine(workDir, assetPath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(destPath)) return;

            var parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            using var input = assets.Open(assetPath);
            using var output = File.Create(destPath);
            input.CopyTo(output);
            return;
        }

        var dirPath = Path.Combine(workDir, assetPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(dirPath);
        foreach (var child in children)
        {
            var childPath = string.IsNullOrEmpty(assetPath) ? child : $"{assetPath}/{child}";
            CopyAssetTreeIfMissing(assets, childPath, workDir);
        }
    }

    private const int MaxConfigBytes = 2 * 1024 * 1024;
    private const int MaxEditableTextBytes = 1024 * 1024;

    public static string GetConfigDirectory(string workDir) => Path.Combine(workDir, "Config");

    public static string GetConfigFilePath(string workDir) => Path.Combine(workDir, "Config.json");

    public static string GetResourceBinPath(string workDir) => Path.Combine(workDir, "Config", "Resource.bin");

    public static (bool Exists, int FolderCount, int FileCount) GetConfigFolderSummary(string workDir)
    {
        var dir = GetConfigDirectory(workDir);
        if (!Directory.Exists(dir))
            return (false, 0, 0);

        try
        {
            var folders = Directory.GetDirectories(dir).Length;
            var files = Directory.GetFiles(dir).Length;
            return (true, folders, files);
        }
        catch
        {
            return (true, 0, 0);
        }
    }

    public static bool IsPathInsideDirectory(string baseDir, string candidatePath)
    {
        var fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(fullCandidate, fullBase, StringComparison.Ordinal) ||
               fullCandidate.StartsWith(fullBase + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static (bool Exists, long SizeBytes) GetConfigFileInfo(string workDir)
    {
        var path = GetConfigFilePath(workDir);
        var info = new FileInfo(path);
        return info.Exists ? (true, info.Length) : (false, 0);
    }

    public static (bool Exists, long SizeBytes) GetResourceBinInfo(string workDir)
    {
        var path = GetResourceBinPath(workDir);
        var info = new FileInfo(path);
        return info.Exists ? (true, info.Length) : (false, 0);
    }

    public static ConfigContainer LoadOrCreateConfig(string workDir)
    {
        return EnsureDefaultConfigExists(workDir);
    }

    public static string ReadConfigJson(string workDir)
    {
        var path = GetConfigFilePath(workDir);
        if (!File.Exists(path))
            EnsureDefaultConfigExists(workDir);
        return File.ReadAllText(path);
    }

    public static long SaveValidatedConfigJson(string workDir, string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("Config.json is empty.");
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxConfigBytes)
            throw new InvalidDataException($"Config file is too large (max {MaxConfigBytes / (1024 * 1024)} MB).");

        ConfigContainer? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.ConfigContainer);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Invalid Config.json syntax: {ex.Message}", ex);
        }

        if (parsed == null)
            throw new InvalidDataException("Config.json deserialized to null.");

        SaveConfig(workDir, parsed);
        return new FileInfo(GetConfigFilePath(workDir)).Length;
    }

    public static async Task<long> ImportConfigJsonAsync(
        Context context,
        Android.Net.Uri uri,
        string workDir,
        CancellationToken cancellationToken = default)
    {
        await using var input = context.ContentResolver?.OpenInputStream(uri)
            ?? throw new InvalidOperationException("Unable to open selected config file stream.");
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (ms.Length + read > MaxConfigBytes)
                throw new InvalidDataException($"Config file is too large (max {MaxConfigBytes / (1024 * 1024)} MB).");
            ms.Write(buffer, 0, read);
        }

        var json = System.Text.Encoding.UTF8.GetString(ms.ToArray());
        // Strip a leading UTF-8 BOM if present so System.Text.Json accepts externally saved files.
        if (json.Length > 0 && json[0] == '\uFEFF')
            json = json[1..];
        return SaveValidatedConfigJson(workDir, json);
    }

    public static async Task<long> ExportConfigJsonAsync(
        Context context,
        Android.Net.Uri uri,
        string workDir,
        CancellationToken cancellationToken = default)
    {
        var json = ReadConfigJson(workDir);
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        await using var output = context.ContentResolver?.OpenOutputStream(uri, "wt")
            ?? context.ContentResolver?.OpenOutputStream(uri)
            ?? throw new InvalidOperationException("Unable to open destination file stream.");
        await output.WriteAsync(bytes, cancellationToken);
        await output.FlushAsync(cancellationToken);
        return bytes.Length;
    }

    public static bool IsEditableTextFile(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".lua", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".cfg", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".ini", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".xml", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".md", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".log", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".yml", StringComparison.OrdinalIgnoreCase);
    }

    public static string ReadEditableTextFile(string workDir, string filePath)
    {
        if (!IsPathInsideDirectory(workDir, filePath))
            throw new InvalidOperationException("Access outside the app workspace is not allowed.");
        var info = new FileInfo(filePath);
        if (!info.Exists)
            throw new FileNotFoundException("File not found.", filePath);
        if (info.Length > MaxEditableTextBytes)
            throw new InvalidDataException($"File is too large to edit in-app (max {MaxEditableTextBytes / 1024} KB).");
        return File.ReadAllText(filePath);
    }

    public static long SaveEditableTextFile(string workDir, string filePath, string content)
    {
        if (!IsPathInsideDirectory(workDir, filePath))
            throw new InvalidOperationException("Access outside the app workspace is not allowed.");

        if (string.Equals(Path.GetFullPath(filePath), Path.GetFullPath(GetConfigFilePath(workDir)), StringComparison.OrdinalIgnoreCase))
            return SaveValidatedConfigJson(workDir, content);

        var bytes = System.Text.Encoding.UTF8.GetBytes(content ?? string.Empty);
        if (bytes.Length > MaxEditableTextBytes)
            throw new InvalidDataException($"File is too large to save in-app (max {MaxEditableTextBytes / 1024} KB).");

        var parent = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var tmp = $"{filePath}.tmp.{Guid.NewGuid():N}";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, filePath, overwrite: true);
            return bytes.Length;
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); }
                catch { /* ignore temp cleanup failure */ }
            }
        }
    }

    public static async Task<(string FileName, string TargetPath, long SizeBytes)> ImportFileToFolderAsync(
        Context context,
        Android.Net.Uri uri,
        string workDir,
        string targetFolder,
        CancellationToken cancellationToken = default)
    {
        if (!IsPathInsideDirectory(workDir, targetFolder))
            throw new InvalidOperationException("Cannot import outside the app workspace.");

        Directory.CreateDirectory(targetFolder);
        var fileName = ResolveSafeDisplayName(context, uri);
        var targetPath = Path.Combine(targetFolder, fileName);

        if (string.Equals(Path.GetFullPath(targetPath), Path.GetFullPath(GetConfigFilePath(workDir)), StringComparison.OrdinalIgnoreCase))
        {
            var cfgBytes = await ImportConfigJsonAsync(context, uri, workDir, cancellationToken);
            return ("Config.json", targetPath, cfgBytes);
        }

        if (string.Equals(Path.GetFullPath(targetPath), Path.GetFullPath(GetResourceBinPath(workDir)), StringComparison.OrdinalIgnoreCase))
        {
            var resBytes = await ImportResourceBinAsync(context, uri, workDir, null, cancellationToken);
            return ("Resource.bin", targetPath, resBytes);
        }

        var tmpPath = $"{targetPath}.tmp.{Guid.NewGuid():N}";
        long totalBytes = 0;
        try
        {
            await using var input = context.ContentResolver?.OpenInputStream(uri)
                ?? throw new InvalidOperationException("Unable to open selected file stream.");
            await using (var output = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024, useAsync: true))
            {
                var buffer = new byte[256 * 1024];
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    totalBytes += read;
                }
                await output.FlushAsync(cancellationToken);
            }

            File.Move(tmpPath, targetPath, overwrite: true);
            return (fileName, targetPath, totalBytes);
        }
        finally
        {
            if (File.Exists(tmpPath))
            {
                try { File.Delete(tmpPath); }
                catch { /* ignore temp cleanup failure */ }
            }
        }
    }

    private static string ResolveSafeDisplayName(Context context, Android.Net.Uri uri)
    {
        string? rawName = null;
        try
        {
            // Query the raw "_display_name" column (OpenableColumns.DISPLAY_NAME) to avoid binding mismatches.
            using var cursor = context.ContentResolver?.Query(uri, ["_display_name"], null, null, null);
            if (cursor != null && cursor.MoveToFirst())
            {
                var idx = cursor.GetColumnIndex("_display_name");
                if (idx >= 0)
                    rawName = cursor.GetString(idx);
            }
        }
        catch
        {
            // Fall back to the URI path segment below.
        }

        if (string.IsNullOrWhiteSpace(rawName))
            rawName = uri.LastPathSegment;

        var name = Path.GetFileName((rawName ?? string.Empty).Replace('\\', '/')).Trim();
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
            throw new InvalidDataException("Could not determine a valid file name for the selected file.");

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new char[name.Length];
        for (var i = 0; i < name.Length; i++)
            cleaned[i] = Array.IndexOf(invalid, name[i]) >= 0 ? '_' : name[i];

        var safe = new string(cleaned).Trim();
        if (string.IsNullOrWhiteSpace(safe) || safe is "." or "..")
            throw new InvalidDataException("Selected file name is not valid.");

        return safe;
    }

    public static void SaveConfig(string workDir, ConfigContainer config)
    {
        Directory.CreateDirectory(workDir);
        var json = JsonSerializer.Serialize(config, ConfigJsonContext.Default.ConfigContainer);
        var path = GetConfigFilePath(workDir);
        var tmp = $"{path}.tmp.{Guid.NewGuid():N}";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

    private static ConfigContainer EnsureDefaultConfigExists(string workDir)
    {
        var path = GetConfigFilePath(workDir);
        if (File.Exists(path))
        {
            try
            {
                var existingJson = File.ReadAllText(path);
                var parsed = JsonSerializer.Deserialize(existingJson, ConfigJsonContext.Default.ConfigContainer);
                if (parsed != null) return parsed;
            }
            catch
            {
                // Fall through and regenerate a valid Config.json if corrupted.
            }
        }

        var config = new ConfigContainer
        {
            MuipServer =
            {
                AdminKey = Guid.NewGuid().ToString()
            },
            ServerOption =
            {
                Language = UtilTools.GetCurrentLanguage()
            }
        };
        SaveConfig(workDir, config);
        return config;
    }

    private static readonly HttpClient ResourceHttpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(30)
    };

    public static bool GetBindLanEnabled(string workDir)
    {
        var cfg = LoadOrCreateConfig(workDir);
        return string.Equals(cfg.HttpServer.BindAddress, "0.0.0.0", StringComparison.Ordinal);
    }

    public static void SetBindLanEnabled(string workDir, bool lanEnabled)
    {
        var cfg = LoadOrCreateConfig(workDir);
        var bind = lanEnabled ? "0.0.0.0" : "127.0.0.1";
        cfg.HttpServer.BindAddress = bind;
        cfg.GameServer.BindAddress = bind;
        SaveConfig(workDir, cfg);
    }

    public static string GetResourceDownloadUrl(string workDir)
    {
        return (LoadOrCreateConfig(workDir).Path.ResourceDownloadUrl ?? string.Empty).Trim();
    }

    public static void SetResourceDownloadUrl(string workDir, string url)
    {
        var cfg = LoadOrCreateConfig(workDir);
        var trimmed = (url ?? string.Empty).Trim();
        if (string.Equals(cfg.Path.ResourceDownloadUrl ?? string.Empty, trimmed, StringComparison.Ordinal))
            return;
        cfg.Path.ResourceDownloadUrl = trimmed;
        SaveConfig(workDir, cfg);
    }

    public static bool HasValidGzipHeader(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 1024)
                return false;
            Span<byte> header = stackalloc byte[2];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return fs.Read(header) == 2 && header[0] == 0x1F && header[1] == 0x8B;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<string?> TryAutoDetectLocalResourceBinAsync(
        Context context,
        string workDir,
        Action<string>? onStatus = null,
        CancellationToken cancellationToken = default)
    {
        var targetPath = GetResourceBinPath(workDir);
        if (HasValidGzipHeader(targetPath))
            return targetPath;

        var candidates = new List<string>();
        var externalFilesDir = context.GetExternalFilesDir(null)?.AbsolutePath;
        if (!string.IsNullOrWhiteSpace(externalFilesDir))
            candidates.Add(Path.Combine(externalFilesDir, "Resource.bin"));
        candidates.Add(Path.Combine(workDir, "Resource.bin"));

        try
        {
#pragma warning disable CS0618
            var downloadsDir = Android.OS.Environment.GetExternalStoragePublicDirectory(
                Android.OS.Environment.DirectoryDownloads)?.AbsolutePath;
#pragma warning restore CS0618
            if (!string.IsNullOrWhiteSpace(downloadsDir))
            {
                candidates.Add(Path.Combine(downloadsDir, "Resource.bin"));
                candidates.Add(Path.Combine(downloadsDir, "March7thHoney", "Resource.bin"));
            }
        }
        catch
        {
            // Ignore public storage lookup failures under scoped storage.
        }

        foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
        {
            if (string.Equals(candidate, targetPath, StringComparison.Ordinal))
                continue;
            if (!HasValidGzipHeader(candidate))
                continue;

            onStatus?.Invoke($"Found local Resource.bin at {candidate}, importing...");
            await CopyStreamToResourceBinAsync(
                () => File.OpenRead(candidate),
                targetPath,
                null,
                cancellationToken);
            return candidate;
        }

        return null;
    }

    public static async Task<long> DownloadResourceBinAsync(
        string url,
        string workDir,
        Action<long, long?>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate((url ?? string.Empty).Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("Resource.bin URL must start with http:// or https://");
        }

        using var response = await ResourceHttpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var totalLength = response.Content.Headers.ContentLength;
        var targetPath = GetResourceBinPath(workDir);
        return await CopyStreamToResourceBinAsync(
            async () => await response.Content.ReadAsStreamAsync(cancellationToken),
            targetPath,
            copied => onProgress?.Invoke(copied, totalLength),
            cancellationToken);
    }

    public static async Task<(bool Ready, string? Error)> TryAutoAcquireResourceBinAsync(
        Context context,
        string workDir,
        Action<string>? onStatus = null,
        CancellationToken cancellationToken = default)
    {
        var targetPath = GetResourceBinPath(workDir);
        if (File.Exists(targetPath))
        {
            if (HasValidGzipHeader(targetPath))
                return (true, null);

            onStatus?.Invoke("Existing Config/Resource.bin is corrupt; trying auto-recovery...");
            try { File.Delete(targetPath); }
            catch { /* ignore */ }
        }

        try
        {
            var foundPath = await TryAutoDetectLocalResourceBinAsync(context, workDir, onStatus, cancellationToken);
            if (!string.IsNullOrEmpty(foundPath))
                return (true, null);
        }
        catch (Exception ex)
        {
            onStatus?.Invoke($"Auto-import skipped: {ex.Message}");
        }

        var url = GetResourceDownloadUrl(workDir);
        if (string.IsNullOrWhiteSpace(url))
            return (false, null);

        try
        {
            onStatus?.Invoke("Downloading Resource.bin...");
            long lastReportedMb = -1;
            var totalBytes = await DownloadResourceBinAsync(
                url,
                workDir,
                (copied, total) =>
                {
                    var mb = copied / (1024 * 1024);
                    if (mb != lastReportedMb)
                    {
                        lastReportedMb = mb;
                        var status = total is > 0
                            ? $"Downloading Resource.bin ({mb} / {total.Value / (1024 * 1024)} MB)..."
                            : $"Downloading Resource.bin ({mb} MB)...";
                        onStatus?.Invoke(status);
                    }
                },
                cancellationToken);
            onStatus?.Invoke($"Downloaded Resource.bin ({totalBytes / (1024.0 * 1024.0):F1} MB).");
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static async Task<long> ImportResourceBinAsync(
        Context context,
        Android.Net.Uri uri,
        string workDir,
        Action<long>? onBytesCopied = null,
        CancellationToken cancellationToken = default)
    {
        var targetPath = GetResourceBinPath(workDir);
        return await CopyStreamToResourceBinAsync(
            () => Task.FromResult(context.ContentResolver?.OpenInputStream(uri)
                ?? throw new InvalidOperationException("Unable to open selected file stream.")),
            targetPath,
            onBytesCopied,
            cancellationToken);
    }

    private static Task<long> CopyStreamToResourceBinAsync(
        Func<Stream> openStream,
        string targetPath,
        Action<long>? onBytesCopied,
        CancellationToken cancellationToken) =>
        CopyStreamToResourceBinAsync(() => Task.FromResult(openStream()), targetPath, onBytesCopied, cancellationToken);

    private static async Task<long> CopyStreamToResourceBinAsync(
        Func<Task<Stream>> openStreamAsync,
        string targetPath,
        Action<long>? onBytesCopied,
        CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var tempPath = $"{targetPath}.tmp.{Guid.NewGuid():N}";
        long totalBytes = 0;

        try
        {
            await using var input = await openStreamAsync();
            await using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true))
            {
                var buffer = new byte[1024 * 1024];
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    totalBytes += read;
                    onBytesCopied?.Invoke(totalBytes);
                }
                await output.FlushAsync(cancellationToken);
            }

            if (totalBytes == 0)
                throw new InvalidDataException("Resource.bin is empty.");
            if (!HasValidGzipHeader(tempPath))
                throw new InvalidDataException("File is not a valid gzipped Resource.bin archive.");

            File.Move(tempPath, targetPath, overwrite: true);
            return totalBytes;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch { /* ignore temp cleanup failure */ }
            }
        }
    }
}

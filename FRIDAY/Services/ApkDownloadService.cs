using Microsoft.AspNetCore.StaticFiles;

namespace FRIDAY.Services;

public sealed record ApkDownloadMetadata(
    bool IsAvailable,
    string PublicUrl,
    string ExpectedPhysicalPath,
    string Platform,
    string FileType,
    string? Version,
    long? FileSizeBytes,
    string? FormattedFileSize);

public sealed class ApkDownloadService
{
    public const string DefaultPublicPath = "/downloads/friday-ai.apk";
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;

    public ApkDownloadService(IWebHostEnvironment env, IConfiguration config)
    {
        _env = env;
        _config = config;
    }

    public ApkDownloadMetadata GetMetadata()
    {
        var webRoot = string.IsNullOrWhiteSpace(_env.WebRootPath)
            ? Path.Combine(_env.ContentRootPath, "wwwroot")
            : _env.WebRootPath;

        var apkPath = Path.Combine(webRoot, "downloads", "friday-ai.apk");
        bool exists = File.Exists(apkPath);

        long? sizeBytes = null;
        string? formattedSize = null;
        if (exists)
        {
            var info = new FileInfo(apkPath);
            sizeBytes = info.Length;
            formattedSize = FormatBytes(info.Length);
        }

        var configuredVersion = _config["MobileApp:ApkVersion"]?.Trim();
        string? version = exists && !string.IsNullOrWhiteSpace(configuredVersion)
            ? configuredVersion
            : null;

        return new ApkDownloadMetadata(
            IsAvailable: exists,
            PublicUrl: DefaultPublicPath,
            ExpectedPhysicalPath: apkPath,
            Platform: "Android",
            FileType: "APK",
            Version: version,
            FileSizeBytes: sizeBytes,
            FormattedFileSize: formattedSize);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.#} KB";
        double mb = kb / 1024.0;
        return $"{mb:0.##} MB";
    }

    public static StaticFileOptions BuildStaticFileOptions()
    {
        var contentTypes = new FileExtensionContentTypeProvider();
        contentTypes.Mappings[".apk"] = "application/vnd.android.package-archive";
        return new StaticFileOptions
        {
            ContentTypeProvider = contentTypes,
            OnPrepareResponse = ctx =>
            {
                if (ctx.File.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Context.Response.Headers.ContentDisposition = $"attachment; filename=\"{ctx.File.Name}\"";
                }
            }
        };
    }
}

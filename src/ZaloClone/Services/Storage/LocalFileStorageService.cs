using Microsoft.EntityFrameworkCore;
using ZaloClone.Data;
using ZaloClone.Models.Entities;

namespace ZaloClone.Services.Storage;

public class LocalFileStorageService : IFileStorageService
{
    private readonly AppDbContext _db;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<LocalFileStorageService> _logger;

    private static readonly Dictionary<string, string[]> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["avatars"] = [".jpg", ".jpeg", ".png", ".webp"],
        ["covers"] = [".jpg", ".jpeg", ".png", ".webp"],
        ["groups"] = [".jpg", ".jpeg", ".png", ".webp"],
        ["chat-images"] = [".jpg", ".jpeg", ".png", ".gif", ".webp"],
        ["chat-files"] = [".pdf", ".docx", ".xlsx", ".pptx", ".zip", ".txt"]
    };

    private static readonly Dictionary<string, long> MaxFileSizes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["avatars"] = 5 * 1024 * 1024,      // 5 MB
        ["covers"] = 5 * 1024 * 1024,       // 5 MB
        ["groups"] = 5 * 1024 * 1024,       // 5 MB
        ["chat-images"] = 10 * 1024 * 1024, // 10 MB
        ["chat-files"] = 50 * 1024 * 1024   // 50 MB
    };

    public LocalFileStorageService(
        AppDbContext db,
        IWebHostEnvironment environment,
        ILogger<LocalFileStorageService> logger)
    {
        _db = db;
        _environment = environment;
        _logger = logger;
    }

    public async Task<string> SaveFileAsync(IFormFile file, string category, CancellationToken cancellationToken = default)
    {
        if (file == null || file.Length == 0)
        {
            throw new ArgumentException("Tệp tải lên không được để trống.", nameof(file));
        }

        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!IsAllowedExtension(file.FileName, category))
        {
            throw new InvalidOperationException($"Định dạng tệp '{ext}' không được hỗ trợ cho mục {category}.");
        }

        if (file.Length > GetMaxSizeBytes(category))
        {
            throw new InvalidOperationException("Kích thước tệp vượt quá giới hạn tối đa cho phép.");
        }

        var now = DateTime.UtcNow;
        bool isPrivateChatFile = category.Equals("chat-images", StringComparison.OrdinalIgnoreCase)
                              || category.Equals("chat-files", StringComparison.OrdinalIgnoreCase);

        var uniqueFileName = $"{Guid.NewGuid():N}{ext}";
        string storageKey = isPrivateChatFile
            ? $"private/{category}/{now:yyyy}/{now:MM}/{uniqueFileName}"
            : $"uploads/{category}/{now:yyyy}/{now:MM}/{uniqueFileName}";

        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms, cancellationToken);
        var data = ms.ToArray();
        var contentType = ResolveContentTypeFromExtension(ext);

        await SaveBytesAsync(storageKey, data, contentType, cancellationToken);

        _logger.LogInformation("Saved file {FileName} ({SizeBytes} bytes) to PostgreSQL key {StorageKey}", file.FileName, data.LongLength, storageKey);
        return storageKey;
    }

    public async Task SaveBytesAsync(string storageKey, byte[] data, string contentType, CancellationToken cancellationToken = default)
    {
        var cleanKey = NormalizeStorageKey(storageKey);
        if (string.IsNullOrEmpty(cleanKey))
        {
            throw new ArgumentException("Storage key không hợp lệ.", nameof(storageKey));
        }

        var resolvedContentType = string.IsNullOrWhiteSpace(contentType)
            ? ResolveContentTypeFromExtension(Path.GetExtension(cleanKey))
            : contentType.Trim();
        var now = DateTimeOffset.UtcNow;

        var existing = await _db.StoredFiles.FirstOrDefaultAsync(f => f.StorageKey == cleanKey, cancellationToken);
        if (existing != null)
        {
            existing.Data = data;
            existing.ContentType = resolvedContentType;
            existing.SizeBytes = data.LongLength;
            existing.UpdatedAt = now;
        }
        else
        {
            _db.StoredFiles.Add(new StoredFile
            {
                StorageKey = cleanKey,
                ContentType = resolvedContentType,
                Data = data,
                SizeBytes = data.LongLength,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<StoredFilePayload?> ReadFileAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        var cleanKey = NormalizeStorageKey(storageKey);
        if (string.IsNullOrEmpty(cleanKey))
        {
            return null;
        }

        var stored = await _db.StoredFiles
            .AsNoTracking()
            .Where(f => f.StorageKey == cleanKey)
            .Select(f => new StoredFilePayload(f.Data, f.ContentType, f.UpdatedAt))
            .FirstOrDefaultAsync(cancellationToken);

        if (stored != null)
        {
            return stored;
        }

        // Fallback đọc từ ổ đĩa cho dữ liệu cũ ở local hoặc file mẫu Development
        var physicalPath = GetPhysicalPath(cleanKey);
        if (!string.IsNullOrEmpty(physicalPath) && File.Exists(physicalPath))
        {
            var bytes = await File.ReadAllBytesAsync(physicalPath, cancellationToken);
            var contentType = ResolveContentTypeFromExtension(Path.GetExtension(physicalPath));
            var lastWrite = new DateTimeOffset(File.GetLastWriteTimeUtc(physicalPath), TimeSpan.Zero);
            return new StoredFilePayload(bytes, contentType, lastWrite);
        }

        return null;
    }

    public string GetPhysicalPath(string storageKey)
    {
        var cleanKey = NormalizeStorageKey(storageKey);
        if (string.IsNullOrEmpty(cleanKey))
        {
            return string.Empty;
        }

        string rootDir;
        string candidatePath;

        if (cleanKey.StartsWith("private/", StringComparison.OrdinalIgnoreCase))
        {
            rootDir = Path.GetFullPath(Path.Combine(_environment.ContentRootPath, "App_Data", "uploads"));
            var subPath = cleanKey["private/".Length..].Replace('/', Path.DirectorySeparatorChar);
            candidatePath = Path.GetFullPath(Path.Combine(rootDir, subPath));
        }
        else if (cleanKey.StartsWith("samples/", StringComparison.OrdinalIgnoreCase))
        {
            rootDir = Path.GetFullPath(Path.Combine(_environment.ContentRootPath, "App_Data", "uploads"));
            var subPath = cleanKey.Replace('/', Path.DirectorySeparatorChar);
            candidatePath = Path.GetFullPath(Path.Combine(rootDir, subPath));
        }
        else
        {
            var webRoot = string.IsNullOrWhiteSpace(_environment.WebRootPath)
                ? Path.Combine(_environment.ContentRootPath, "wwwroot")
                : _environment.WebRootPath;
            rootDir = Path.GetFullPath(webRoot);
            var normalizedKey = cleanKey.Replace('/', Path.DirectorySeparatorChar);
            candidatePath = Path.GetFullPath(Path.Combine(rootDir, normalizedKey));
        }

        var rootPrefix = rootDir.EndsWith(Path.DirectorySeparatorChar)
            ? rootDir
            : rootDir + Path.DirectorySeparatorChar;

        return candidatePath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
            ? candidatePath
            : string.Empty;
    }

    public async Task DeleteFileAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        var cleanKey = NormalizeStorageKey(storageKey);
        if (string.IsNullOrEmpty(cleanKey))
        {
            return;
        }

        await _db.StoredFiles
            .Where(f => f.StorageKey == cleanKey)
            .ExecuteDeleteAsync(cancellationToken);

        var physicalPath = GetPhysicalPath(cleanKey);
        if (!string.IsNullOrEmpty(physicalPath) && File.Exists(physicalPath))
        {
            File.Delete(physicalPath);
            _logger.LogInformation("Deleted legacy physical file at {PhysicalPath}", physicalPath);
        }
    }

    public string GetRelativeUrl(string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
        {
            return string.Empty;
        }

        return storageKey.StartsWith('/') ? storageKey : $"/{storageKey}";
    }

    public bool IsAllowedExtension(string fileName, string category)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (AllowedExtensions.TryGetValue(category, out var allowed))
        {
            return allowed.Contains(ext);
        }

        return false;
    }

    public long GetMaxSizeBytes(string category)
    {
        if (MaxFileSizes.TryGetValue(category, out var limit))
        {
            return limit;
        }

        return 10 * 1024 * 1024; // Mặc định 10MB
    }

    public static string ResolveContentTypeFromExtension(string? ext)
    {
        return (ext ?? string.Empty).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".pdf" => "application/pdf",
            ".txt" => "text/plain",
            ".zip" => "application/zip",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            _ => "application/octet-stream"
        };
    }

    private static string NormalizeStorageKey(string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
        {
            return string.Empty;
        }

        var clean = storageKey.Replace('\\', '/').TrimStart('/');
        var qIdx = clean.IndexOf('?');
        if (qIdx >= 0)
        {
            clean = clean[..qIdx];
        }

        return clean;
    }
}

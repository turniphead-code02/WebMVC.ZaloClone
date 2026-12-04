namespace ZaloClone.Services.Storage;

public sealed record StoredFilePayload(byte[] Data, string ContentType, DateTimeOffset UpdatedAt);

public interface IFileStorageService
{
    Task<string> SaveFileAsync(IFormFile file, string category, CancellationToken cancellationToken = default);
    Task SaveBytesAsync(string storageKey, byte[] data, string contentType, CancellationToken cancellationToken = default);
    Task<StoredFilePayload?> ReadFileAsync(string storageKey, CancellationToken cancellationToken = default);
    Task DeleteFileAsync(string storageKey, CancellationToken cancellationToken = default);
    string GetRelativeUrl(string storageKey);
    string GetPhysicalPath(string storageKey);
    bool IsAllowedExtension(string fileName, string category);
    long GetMaxSizeBytes(string category);
}

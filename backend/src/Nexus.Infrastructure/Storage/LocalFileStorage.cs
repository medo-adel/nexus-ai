using Microsoft.Extensions.Configuration;

namespace Nexus.Infrastructure.Storage;

/// <summary>
/// Local file storage for uploaded knowledge bytes (entities §9.1).
/// Files live under the configured base path (default
/// <c>data/knowledge</c> relative to the API working directory; in
/// Docker the <c>knowledge-data</c> volume is mounted there AND in the
/// AI service at the same path, so ingestion can read the bytes).
/// Layout: <c>{orgId}/{documentId}/v{version}/{safe-file-name}</c>.
/// The stored value is a RELATIVE path, never a public URL.
/// </summary>
public sealed class LocalFileStorage : Nexus.Application.Common.Interfaces.IKnowledgeFileStorage
{
    private readonly string _basePath;

    public LocalFileStorage(IConfiguration configuration)
    {
        // Flat NEXUS_* env var first (the codebase convention — see
        // HealthEndpoints reading NEXUS_AI_SERVICE_URL), then the
        // appsettings key Nexus:KnowledgeStoragePath, then the default.
        // In Docker, compose sets NEXUS_KNOWLEDGE_STORAGE_PATH to
        // /app/data/knowledge — the same path the knowledge-data volume
        // is mounted at in BOTH the api and ai-service containers.
        _basePath = configuration["NEXUS_KNOWLEDGE_STORAGE_PATH"]
            ?? configuration["Nexus:KnowledgeStoragePath"]
            ?? "data/knowledge";
    }

    public string SafeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        foreach (var invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        name = name.Trim();
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
        {
            name = "document";
        }

        return name.Length > 200 ? name[^200..] : name;
    }

    public async Task<string> SaveAsync(
        Guid organizationId, Guid documentId, int version, string fileName,
        byte[] bytes, CancellationToken ct = default)
    {
        var safeName = SafeFileName(fileName);
        var relative = Path.Combine(
            organizationId.ToString(), documentId.ToString(), $"v{version}", safeName);
        var fullPath = Path.Combine(_basePath, relative);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllBytesAsync(fullPath, bytes, ct);
        return relative.Replace('\\', '/');
    }

    public Task DeleteDocumentAsync(Guid organizationId, Guid documentId, CancellationToken ct = default)
    {
        var directory = Path.Combine(_basePath, organizationId.ToString(), documentId.ToString());
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        return Task.CompletedTask;
    }

    public Task DeleteVersionAsync(Guid organizationId, Guid documentId, int version, CancellationToken ct = default)
    {
        var directory = Path.Combine(
            _basePath, organizationId.ToString(), documentId.ToString(), $"v{version}");
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        return Task.CompletedTask;
    }
}

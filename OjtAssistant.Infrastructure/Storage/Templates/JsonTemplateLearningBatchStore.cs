using System.Security.Cryptography;
using System.Text.Json;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Infrastructure.Storage.Memory;

namespace OjtAssistant.Infrastructure.Storage.Templates;

public sealed class JsonTemplateLearningBatchStore(MemoryStorageOptions options) : ITemplateLearningBatchStore
{
    private readonly MemoryPathResolver _paths = new(options);
    private sealed record Envelope(int Version, MemoryScope Scope, string Key, string Hash, TemplateLearningBatch Batch);

    public async Task<TemplateLearningBatch?> LoadAsync(MemoryScope scope, string key, CancellationToken token)
    {
        try
        {
            await using var stream = new FileStream(GetPath(scope, key), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 8192, FileOptions.Asynchronous);
            var saved = await JsonSerializer.DeserializeAsync<Envelope>(stream, cancellationToken: token);
            return saved is { Version: 1, Batch: not null } && saved.Scope == scope && saved.Key == key &&
                saved.Hash == Hash(saved.Batch) ? saved.Batch : null;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException) { return null; }
        catch (ArgumentException) { return null; }
    }

    public Task SaveAsync(MemoryScope scope, string key, TemplateLearningBatch batch, CancellationToken token) =>
        AtomicFileWriter.WriteAsync(GetPath(scope, key), (stream, ct) => JsonSerializer.SerializeAsync(stream,
            new Envelope(1, scope, key, Hash(batch), batch), cancellationToken: ct), overwrite: true, token);

    private string GetPath(MemoryScope scope, string key)
    {
        if (key.Length != 64 || !key.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid batch key.", nameof(key));
        return Path.Combine(_paths.GetScopeDirectory(scope), "Templates", "Learning", key + ".json");
    }

    private static string Hash(TemplateLearningBatch batch) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(batch)));
}

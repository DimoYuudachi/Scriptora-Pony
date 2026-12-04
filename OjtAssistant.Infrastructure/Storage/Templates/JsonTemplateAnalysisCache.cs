using System.Text.Json;
using System.Text.Json.Serialization;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Infrastructure.Storage.Memory;

namespace OjtAssistant.Infrastructure.Storage.Templates;

/// <summary>
/// テンプレート分析結果をユーザー別にJSONで保存する
/// </summary>
public sealed class JsonTemplateAnalysisCache : ITemplateAnalysisCache
{
    private sealed record CacheEnvelope(int SchemaVersion, MemoryScope Scope, string Key, string Checksum, TemplateDefinition Definition);
    private readonly MemoryPathResolver _paths;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public JsonTemplateAnalysisCache(MemoryStorageOptions options)
    {
        _paths = new MemoryPathResolver(options);
    }

    private string GetPath(MemoryScope scope, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key.Length != 64 || !key.All(Uri.IsHexDigit))
            throw new ArgumentException("分析キーが正しくありません。", nameof(key));

        return Path.Combine(_paths.GetScopeDirectory(scope), "Templates", key + ".json");
    }

    public async Task<TemplateDefinition?> LoadAsync(
        MemoryScope scope, string key,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(scope, key);
        try
        {
            await using var stream = new FileStream(path, FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete);
            var envelope = await JsonSerializer.DeserializeAsync<CacheEnvelope>(stream, Options, cancellationToken);
            if (envelope is null || envelope.SchemaVersion != 1 || envelope.Scope != scope || envelope.Key != key ||
                envelope.Definition is null || envelope.Checksum != Checksum(envelope.Definition)) return null;
            return envelope.Definition;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException) { return null; }
        catch (ArgumentException) { return null; }
    }

    public async Task SaveAsync(
        MemoryScope scope, string key, TemplateDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(scope, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew,
                FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, new CacheEnvelope(1, scope, key, Checksum(definition), definition), Options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private static string Checksum(TemplateDefinition definition) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(definition, Options)));
}

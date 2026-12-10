using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Infrastructure.Storage.Memory;

namespace OjtAssistant.Infrastructure.Storage.Templates;

/// <summary>One atomically published document per approved version, partitioned by owner.</summary>
public sealed class JsonTemplateRegistry(MemoryStorageOptions options) : ITemplateRegistry
{
    private const int SchemaVersion = 1;
    private readonly MemoryPathResolver _paths = new(options);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public async IAsyncEnumerable<TemplateRegistration> ReadLatestAsync(MemoryScope scope,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = GetScopeRoot(scope);
        if (!Directory.Exists(root))
            yield break;

        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Guid.TryParseExact(Path.GetFileName(directory), "N", out var id) && id != Guid.Empty &&
                await LoadAsync(scope, id, cancellationToken: cancellationToken) is { } registration)
                yield return registration;
        }
    }

    public Task<TemplateRegistration?> LoadAsync(MemoryScope scope, Guid templateId, int? version = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = GetDirectory(scope, templateId);
        if (version is <= 0)
            throw new ArgumentOutOfRangeException(nameof(version));

        var number = version ?? LatestVersion(directory);
        return number == 0
            ? Task.FromResult<TemplateRegistration?>(null)
            : ReadAsync(directory, scope, templateId, number, cancellationToken);
    }

    public async Task PublishAsync(TemplateVersion version, TemplateWorkbookBinding binding,
        CancellationToken cancellationToken = default)
    {
        var directory = GetDirectory(version.Scope, version.TemplateId);
        await using var lease = await AcquireAsync(directory, cancellationToken);
        int latest = LatestVersion(directory);
        RequireVersion(version.Number - 1, latest);
        if (latest > 0 && await ReadAsync(directory, version.Scope, version.TemplateId, latest, cancellationToken) is null)
            throw new InvalidDataException("Current template version is missing.");

        ValidateBinding(version, binding);
        await WriteAsync(directory, new TemplateRegistration(version, [binding], binding.DocumentId,
            binding.ContentVersion), overwrite: false, cancellationToken);
    }

    public async Task SaveBindingAsync(MemoryScope scope, Guid templateId, int expectedVersion,
        TemplateWorkbookBinding binding, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedVersion);
        var directory = GetDirectory(scope, templateId);
        await using var lease = await AcquireAsync(directory, cancellationToken);
        int latest = LatestVersion(directory);
        RequireVersion(expectedVersion, latest);
        var saved = await ReadAsync(directory, scope, templateId, latest, cancellationToken)
            ?? throw new InvalidDataException("Current template version is missing.");

        ValidateBinding(saved.Version, binding);
        var next = saved.Bindings.Where(item => item.DocumentId != binding.DocumentId ||
            item.Target.SheetName != binding.Target.SheetName).Append(binding).ToArray();
        await WriteAsync(directory, saved with { Bindings = next }, overwrite: true, cancellationToken);
    }

    private string GetDirectory(MemoryScope scope, Guid templateId)
    {
        if (templateId == Guid.Empty)
            throw new ArgumentException("Template ID cannot be empty.", nameof(templateId));
        return Path.Combine(GetScopeRoot(scope), templateId.ToString("N"));
    }

    private string GetScopeRoot(MemoryScope scope) =>
        Path.Combine(_paths.GetScopeDirectory(scope), "ApprovedTemplates");

    private Task<FileStream> AcquireAsync(string directory, CancellationToken token) =>
        MemoryFileLock.AcquireAsync(Path.Combine(directory, ".registry.lock"), options.LockTimeout, token);

    private static int LatestVersion(string directory)
    {
        if (!Directory.Exists(directory))
            return 0;
        int latest = 0;
        foreach (string file in Directory.EnumerateFiles(directory, "version-*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Length == 18 &&
                int.TryParse(name.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                latest = Math.Max(latest, number);
        }
        return latest;
    }

    private static string VersionPath(string directory, int version) =>
        Path.Combine(directory, FormattableString.Invariant($"version-{version:D10}.json"));

    private static async Task<TemplateRegistration?> ReadAsync(string directory, MemoryScope scope, Guid id, int number,
        CancellationToken token)
    {
        try
        {
            await using var stream = new FileStream(VersionPath(directory, number), FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 8192, useAsync: true);
            var saved = await JsonSerializer.DeserializeAsync<Envelope>(stream, JsonOptions, token);
            if (saved is null || saved.SchemaVersion != SchemaVersion || saved.Scope != scope ||
                saved.TemplateId != id || saved.Number != number ||
                string.IsNullOrWhiteSpace(saved.ApprovalDocumentId) || string.IsNullOrWhiteSpace(saved.ApprovalContentVersion))
                throw new InvalidDataException("Invalid template registration ownership or version.");

            var version = TemplateVersion.FromStored(id, number, scope, saved.Definition,
                TemplateStructureFingerprint.FromStored(saved.FingerprintAlgorithm, saved.Fingerprint),
                saved.Conditions, saved.ApprovedBy, saved.ApprovedAt, saved.PublishedTypes);
            if (saved.Bindings.Count == 0)
                throw new InvalidDataException("An approved version has no bindings.");

            var targets = new HashSet<(string DocumentId, string SheetName)>();
            foreach (var binding in saved.Bindings)
            {
                ValidateBinding(version, binding);
                if (!targets.Add((binding.DocumentId, binding.Target.SheetName)))
                    throw new InvalidDataException("Duplicate stored workbook binding.");
            }

            return new TemplateRegistration(version, saved.Bindings, saved.ApprovalDocumentId, saved.ApprovalContentVersion);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            throw new InvalidDataException("The stored template registration is invalid.", exception);
        }
    }

    private static void ValidateBinding(TemplateVersion version, TemplateWorkbookBinding binding)
    {
        if (binding is null || string.IsNullOrWhiteSpace(binding.DocumentId) ||
            string.IsNullOrWhiteSpace(binding.ContentVersion) || string.IsNullOrWhiteSpace(binding.ConfirmedBy) ||
            binding.Target is null || binding.History is null)
            throw new InvalidDataException("Invalid workbook binding.");

        var fieldIds = version.Definition.GetAllFields().Select(field => field.Id).ToHashSet(StringComparer.Ordinal);
        var sheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheet in binding.History.Prepend(binding.Target))
        {
            if (sheet is null || string.IsNullOrWhiteSpace(sheet.SheetName) || !sheetNames.Add(sheet.SheetName) ||
                sheet.Layout is null || sheet.FixedLabels is null || sheet.Fields is null || !fieldIds.SetEquals(sheet.Fields.Keys) ||
                sheet.FixedLabels.Any(label => label is null || !sheet.Layout.Contains(label)) ||
                sheet.Fields.Values.Any(field => field is null || !Enum.IsDefined(field.State) ||
                    (field.State == FieldBindingState.Bound) != (field.Range is not null) ||
                    (field.Range is { } range && (!sheet.Layout.Contains(range.Start) ||
                        !sheet.Layout.Contains(range.End) || sheet.FixedLabels.Any(range.Contains)))))
                throw new InvalidDataException("Invalid stored sheet mapping.");

            _ = TemplateStructureFingerprint.FromStored(sheet.FingerprintAlgorithm, sheet.Fingerprint);
            var ranges = new List<CellRange>();
            foreach (var field in sheet.Fields.Values)
            {
                if (field.Range is not { } range)
                    continue;
                if (ranges.Any(range.Overlaps))
                    throw new InvalidDataException("Stored field mappings overlap.");
                ranges.Add(range);
            }
        }
    }

    private static Task WriteAsync(string directory, TemplateRegistration registration, bool overwrite, CancellationToken token)
    {
        var version = registration.Version;
        var envelope = new Envelope(SchemaVersion, version.Scope, version.TemplateId, version.Number,
            version.Definition, TemplateStructureFingerprint.AlgorithmVersion, version.StructureFingerprint.Hash,
            version.Conditions, version.ApprovedBy, version.ApprovedAt, version.PublishedTypes, registration.Bindings,
            registration.ApprovalDocumentId, registration.ApprovalContentVersion);
        return AtomicFileWriter.WriteAsync(VersionPath(directory, version.Number),
            (stream, cancellationToken) => JsonSerializer.SerializeAsync(stream, envelope, JsonOptions, cancellationToken),
            overwrite, token);
    }

    private static void RequireVersion(int expected, int actual)
    {
        if (expected != actual)
            throw new TemplateVersionConflictException(expected, actual);
    }

    private sealed record Envelope(int SchemaVersion, MemoryScope Scope, Guid TemplateId, int Number,
        TemplateDefinition Definition, int FingerprintAlgorithm, string Fingerprint,
        IReadOnlyDictionary<string, FieldCondition> Conditions, string ApprovedBy, DateTimeOffset ApprovedAt,
        IReadOnlyDictionary<string, FieldDataType> PublishedTypes, IReadOnlyList<TemplateWorkbookBinding> Bindings,
        string ApprovalDocumentId, string ApprovalContentVersion);
}

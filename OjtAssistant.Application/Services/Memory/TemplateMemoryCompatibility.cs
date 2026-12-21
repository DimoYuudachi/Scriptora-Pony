using System.Security.Cryptography;
using System.Text.Json;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Application.Services.Memory;

internal static class TemplateMemoryCompatibility
{
    public static IReadOnlyDictionary<string, string> Fields(TemplateVersion version) =>
        Fields(version.Definition, version.Conditions);

    public static IReadOnlyDictionary<string, string> Fields(TemplateDefinition definition,
        IReadOnlyDictionary<string, FieldCondition> conditions) =>
        definition.GetAllFields().ToDictionary(field => field.Id, field =>
        {
            var contract = Hash(new
            {
                Contract = 1, field.Id, field.DataType, field.Description, field.Instructions, field.IsRequired,
                field.MinValue, field.MaxValue, field.MaxLength,
                Condition = conditions.GetValueOrDefault(field.Id)
            });
            // Keep the persisted contract for templates using the original defaults.
            return field.AllowHistoricalDraft || field.UseMiddleDotBullets || field.OmitFinalPeriod
                ? Hash(new { contract, field.AllowHistoricalDraft, field.UseMiddleDotBullets, field.OmitFinalPeriod })
                : contract;
        }, StringComparer.Ordinal);

    internal static string Hash<T>(T input) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input)));

    internal static MemoryCategory Category(TemplateMemoryKind kind) => kind switch
    {
        TemplateMemoryKind.HistoricalEvent => MemoryCategory.HistoricalFact,
        TemplateMemoryKind.StableFact => MemoryCategory.BusinessKnowledge,
        TemplateMemoryKind.WritingStyle => MemoryCategory.Preference,
        TemplateMemoryKind.FieldRule => MemoryCategory.TemplateRule,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

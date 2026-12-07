namespace OjtAssistant.Core.Models.Templates;

/// <summary>A null expected value checks presence. Missing keys denote unconfirmed input.</summary>
public sealed record FieldCondition(string InputId, bool FromField, string? ExpectedValue = null)
{
    public bool? Evaluate(IReadOnlyDictionary<string, string?> confirmedInputs,
        IReadOnlyDictionary<string, string?> confirmedFields)
    {
        var values = FromField ? confirmedFields : confirmedInputs;
        if (!values.TryGetValue(InputId, out var value))
            return null;

        return ExpectedValue is null
            ? !string.IsNullOrWhiteSpace(value)
            : string.Equals(value, ExpectedValue, StringComparison.Ordinal);
    }
}

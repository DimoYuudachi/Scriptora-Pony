namespace OjtAssistant.Core.Models.Templates;

public sealed record FieldFillFrequency
{
    public FieldFillFrequency(int filled, int observed, int excluded)
    {
        if (filled < 0 || observed < filled || excluded < 0)
            throw new ArgumentOutOfRangeException(nameof(filled), "Invalid observation counts.");
        Filled = filled;
        Observed = observed;
        Excluded = excluded;
    }

    public int Filled { get; }
    public int Observed { get; }
    public int Excluded { get; }
    public double? Rate => Observed == 0 ? null : (double)Filled / Observed;

    public static FieldFillFrequency FromObservations(IEnumerable<(bool? Applies, string? Value)> observations)
    {
        int filled = 0, observed = 0, excluded = 0;
        foreach (var (applies, value) in observations)
        {
            if (applies != true)
            {
                excluded++;
                continue;
            }

            observed++;
            if (!string.IsNullOrWhiteSpace(value))
                filled++;
        }

        return new FieldFillFrequency(filled, observed, excluded);
    }
}

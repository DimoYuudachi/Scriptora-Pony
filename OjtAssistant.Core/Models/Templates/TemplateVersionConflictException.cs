namespace OjtAssistant.Core.Models.Templates;

public sealed class TemplateVersionConflictException(int expectedVersion, int actualVersion)
    : InvalidOperationException($"Expected template version {expectedVersion} but found version {actualVersion}.")
{
    public int ExpectedVersion { get; } = expectedVersion;
    public int ActualVersion { get; } = actualVersion;
}

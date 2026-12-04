using System.Text.RegularExpressions;

namespace OjtAssistant.Core.Models.Memory;

/// <summary>
/// メモリの所属範囲
/// </summary>
public sealed record MemoryScope
{
    private static readonly Regex IdPattern = new(
        @"\A[a-z0-9][a-z0-9_-]{0,63}\z",
        RegexOptions.CultureInvariant);

    public string UserId { get; }

    public string WorkspaceId { get; }

    public MemoryScope(
        string userId,
        string workspaceId)
    {
        UserId = ValidateId(
            userId, nameof(userId));

        WorkspaceId = ValidateId(
            workspaceId, nameof(workspaceId));
    }

    /// <summary>
    /// 識別子を検証する
    /// </summary>
    private static string ValidateId(
        string value,
        string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            value, parameterName);

        if (!IdPattern.IsMatch(value))
        {
            throw new ArgumentException(
                "識別子の形式が正しくありません。",
                parameterName);
        }

        return value;
    }
}

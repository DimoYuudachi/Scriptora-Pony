using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// スプレッドシート書き込みインターフェース
/// </summary>
public interface ISpreadsheetWriter
{
    Task<SpreadsheetWriteResult> WriteAsync(
        SpreadsheetWritePlan plan,
        CancellationToken cancellationToken = default);
}

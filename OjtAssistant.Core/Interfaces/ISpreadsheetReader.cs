using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// スプレッドシート読み込みインターフェース
/// </summary>
public interface ISpreadsheetReader
{
    SpreadsheetDocument Read(string filePath);
}

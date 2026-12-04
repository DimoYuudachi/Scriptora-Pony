using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// メモリ文書の出力インターフェース
/// </summary>
public interface IMemoryDocumentExporter
{
    MemoryDocument Export(
        MemoryExportRequest request);
}

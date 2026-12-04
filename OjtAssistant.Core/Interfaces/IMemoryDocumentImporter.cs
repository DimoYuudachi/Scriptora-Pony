using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// メモリ文書の取り込みインターフェース
/// </summary>
public interface IMemoryDocumentImporter
{
    IReadOnlyList<MemoryEntry> Import(
        MemoryDocument document,
        MemoryScope targetScope);
}

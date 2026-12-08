using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>
/// 長期記憶の更新サービス
/// </summary>
public sealed class MemoryUpdateService
{
    private readonly IMemoryStore _store;
    private readonly MemoryCandidateValidator _validator;

    public MemoryUpdateService(
        IMemoryStore store,
        MemoryCandidateValidator validator)
    {
        _store = store
            ?? throw new ArgumentNullException(nameof(store));

        _validator = validator
            ?? throw new ArgumentNullException(nameof(validator));
    }

    /// <summary>
    /// 抽出された記憶候補を保存する
    /// </summary>
    public async Task<MemorySnapshot> UpdateAsync(
        MemoryExtractionRequest request,
        MemoryExtractionResult result,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _validator.ValidateRequest(request);

        var snapshot = await _store.LoadAsync(
            request.Scope,
            cancellationToken)
            ?? MemorySnapshot.CreateEmpty(request.Scope);

        if (snapshot.Scope != request.Scope)
        {
            throw new UnauthorizedAccessException(
                "メモリの所属範囲が一致しません。");
        }

        // 最新の記憶を使用して重複を検証する
        var currentRequest = request with
        {
            ExistingMemories = snapshot.Entries.Where(entry => entry.TemplateRegistrationId is null).ToArray()
        };

        var validated = _validator.ValidateResult(
            currentRequest,
            result);

        if (validated.Candidates.Count == 0)
        {
            return snapshot;
        }

        var entries = validated.Candidates
            .Select(candidate => MemoryEntryFactory.FromCandidate(validated.Scope, candidate) with
            {
                SourceReference = validated.SourceDraftId.ToString("D")
            });

        var updated = snapshot with
        {
            Entries = snapshot.Entries
                .Concat(entries)
                .ToArray()
        };

        return await _store.SaveAsync(
            updated,
            snapshot.Version,
            $"記憶候補を{validated.Candidates.Count}件追加",
            cancellationToken);
    }
}

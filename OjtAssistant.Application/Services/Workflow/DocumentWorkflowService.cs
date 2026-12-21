using System.Security.Cryptography;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Writing;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Application.Services.Memory;

namespace OjtAssistant.Application.Services.Workflow;

/// <summary>
/// 文書作成処理全体を制御するサービス
/// </summary>
public sealed class DocumentWorkflowService
    : IDocumentWorkflowService
{
    private readonly IContentGenerator _generator;

    private readonly SpreadsheetWritePlanner _planner;

    private readonly ISpreadsheetWriter _writer;

    private readonly WorkflowRecoveryService? _recovery;

    private readonly IMemoryContextBuilder? _memoryContextBuilder;
    private readonly WeeklyHistoryMemoryService? _historyMemory;

    public DocumentWorkflowService(
    IContentGenerator generator,
    SpreadsheetWritePlanner planner,
    ISpreadsheetWriter writer,
    WorkflowRecoveryService? recovery = null,
    IMemoryContextBuilder? memoryContextBuilder = null, WeeklyHistoryMemoryService? historyMemory = null)
    {
        _generator = generator
            ?? throw new ArgumentNullException(nameof(generator));

        _planner = planner
            ?? throw new ArgumentNullException(nameof(planner));

        _writer = writer
            ?? throw new ArgumentNullException(nameof(writer));

        _recovery = recovery;
        _memoryContextBuilder = memoryContextBuilder;
        _historyMemory = historyMemory;
    }

    /// <summary>
    /// AIによる下書きを生成する
    /// </summary>
    public async Task<WorkflowDraft> GenerateDraftAsync(
        string sourceFilePath,
        ContentGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            sourceFilePath);

        cancellationToken.ThrowIfCancellationRequested();

        var sourcePath = Path.GetFullPath(
            sourceFilePath);

        ValidateSourcePath(sourcePath);

        // 生成開始前のファイル状態を記録する
        var originalHash = await CalculateHashAsync(
            sourcePath,
            cancellationToken);

        if (request.ExpectedSourceHash is not null && !string.Equals(request.ExpectedSourceHash, originalHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("元のファイルが変更されています。ファイルを選び直してください。");

        if (request.TemplateContext is null)
            request = await AttachMemoryAsync(request, sourcePath, cancellationToken);

        var generation = await _generator.GenerateAsync(
            request,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        ValidateGeneration(request, generation);

        // AI処理中のファイル変更を検出する
        var currentHash = await CalculateHashAsync(
            sourcePath,
            cancellationToken);

        if (!string.Equals(
            originalHash,
            currentHash,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "生成処理中に元のファイルが変更されました。");
        }

        var draft = new WorkflowDraft
        {
            Scope = request.Scope,

            TemplateId = request.TemplateId,

            Template = request.Template,

            Generation = generation,

            SourceFilePath = sourcePath,

            SourceFileHash = originalHash,
            TemplateContext = request.TemplateContext,
            TemplateApprovalVersion = request.TemplateContext is null ? null : WorkflowDraft.CurrentTemplateApprovalVersion,
            UsedMemoryDates = GenerationPromptBuilder.GetPromptMemoryEntries(request)
                .Select(entry => DateOnly.FromDateTime(entry.UpdatedAt.LocalDateTime)).Distinct().OrderDescending().ToArray(),
            WeeklyProcessingMode = request.TemplateContext is null &&
                MemoryAccessPolicy.CanProcess(request.ProcessingMode, request.AllowExternalProcessing) ? request.ProcessingMode : null,
            MemoryInstructions = request.AdditionalInstructions.Split(["\r\n", "\n"], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        };

        if (_recovery is not null)
        {
            await _recovery.SaveDraftAsync(
                draft,
                cancellationToken);
        }

        return draft;
    }

    /// <summary>
    /// 承認された内容をExcelファイルに出力する
    /// </summary>
    public async Task<SpreadsheetWriteResult> ExportAsync(
        WorkflowExportRequest request,
        CancellationToken cancellationToken = default)
    {
        var plan = await CreatePlanAsync(_planner, request, cancellationToken);
        return await _writer.WriteAsync(
            plan,
            cancellationToken);
    }

    internal static async Task<SpreadsheetWritePlan> CreatePlanAsync(SpreadsheetWritePlanner planner,
        WorkflowExportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        cancellationToken.ThrowIfCancellationRequested();

        ValidateExportRequest(request);

        var draft = request.Draft;
        if (draft.TemplateContext is not null)
        {
            if (request.AllowOverwriteExistingCells)
                throw new InvalidDataException("Approved template exports cannot overwrite source values.");
            TemplateDraftReview.Validate(draft, request.ApprovedFields, publishing: true);
        }

        // 下書き生成時のファイル状態を確認する
        var currentHash = await CalculateHashAsync(
            draft.SourceFilePath,
            cancellationToken);

        if (!string.Equals(
            draft.SourceFileHash,
            currentHash,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "下書き生成後に元のファイルが変更されました。");
        }

        var writeRequest = new SpreadsheetWriteRequest
        {
            Scope = request.Scope,

            TemplateId = draft.TemplateId,

            Template = draft.Template,

            Generation = draft.Generation,

            SourceFilePath = draft.SourceFilePath,

            OutputFilePath = request.OutputFilePath,

            ApprovedFields = request.ApprovedFields,
            TemplateTypedValues = draft.TemplateContext is not null,

            AllowOverwriteExistingCells =
                request.AllowOverwriteExistingCells
        };

        var plan = await planner.CreateAsync(
            writeRequest,
            cancellationToken);

        // 計画生成中のファイル変更を検出する
        if (!string.Equals(
            draft.SourceFileHash,
            plan.SourceFileHash,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "書き込み計画の生成中にファイルが変更されました。");
        }

        cancellationToken.ThrowIfCancellationRequested();

        return plan;
    }

    /// <summary>
    /// 入力ファイルを検証する
    /// </summary>
    private static void ValidateSourcePath(
        string sourcePath)
    {
        if (!string.Equals(
            Path.GetExtension(sourcePath),
            ".xlsx",
            StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                "xlsx形式のみ対応しています。");
        }

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException(
                "元のファイルが存在しません。");
        }
    }

    /// <summary>
    /// AI生成結果の所属情報を検証する
    /// </summary>
    private static void ValidateGeneration(
        ContentGenerationRequest request,
        ContentGenerationResult generation)
    {
        ArgumentNullException.ThrowIfNull(generation);

        if (generation.Scope != request.Scope)
        {
            throw new UnauthorizedAccessException(
                "生成結果の所属範囲が一致しません。");
        }

        if (!string.Equals(
            generation.TemplateId,
            request.TemplateId,
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "テンプレートIDが一致しません。");
        }

        if (generation.TargetDate != request.TargetDate)
        {
            throw new InvalidDataException(
                "生成対象日が一致しません。");
        }
    }

    /// <summary>
    /// 出力要求を検証する
    /// </summary>
    private static void ValidateExportRequest(
        WorkflowExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Scope);

        ArgumentNullException.ThrowIfNull(request.Draft);

        ArgumentNullException.ThrowIfNull(
            request.Draft.Generation);

        ArgumentNullException.ThrowIfNull(
            request.ApprovedFields);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            request.OutputFilePath);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            request.Draft.SourceFileHash);

        if (request.Scope != request.Draft.Scope ||
            request.Scope != request.Draft.Generation.Scope)
        {
            throw new UnauthorizedAccessException(
                "下書きの所属範囲が一致しません。");
        }

        if (!string.Equals(
            request.Draft.TemplateId,
            request.Draft.Generation.TemplateId,
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "テンプレートIDが一致しません。");
        }

        if (request.ApprovedFields.Count == 0 && (request.Draft.TemplateContext is null || !request.EmptyReviewConfirmed))
        {
            throw new InvalidDataException(
                "承認された項目がありません。");
        }
    }

    /// <summary>
    /// ファイルのSHA-256を計算する
    /// </summary>
    internal static async Task<string> CalculateHashAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);

        var hash = await SHA256.HashDataAsync(
            stream,
            cancellationToken);

        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// 文書生成に必要な長期記憶を取得する
    /// </summary>
    private async Task<ContentGenerationRequest> AttachMemoryAsync(
        ContentGenerationRequest request, string sourcePath,
        CancellationToken cancellationToken)
    {
        var documentId = _historyMemory is null ? MemoryDocumentIdentity.FromPath(sourcePath)
            : await _historyMemory.ResolveDocumentIdAsync(request.Scope, sourcePath, cancellationToken);
        request = request with { DocumentId = documentId };
        if (_memoryContextBuilder is null ||
            request.Memory is not null)
        {
            return request;
        }

        var taskDescription = string.Join(
            Environment.NewLine,
            new[]
            {
            request.Template.Name,
            request.AdditionalInstructions
            }
            .Concat(request.Facts.Select(fact => fact.Content))
            .Where(value => !string.IsNullOrWhiteSpace(value)));

        var contextRequest = new MemoryContextRequest
        {
            Scope = request.Scope,
            DocumentId = documentId,
            BeforeDate = request.TargetDate,

            TaskDescription = taskDescription,
            Keywords = request.Facts.SelectMany(fact => fact.Content.Split(
                    [' ', '　', '、', '。', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Where(word => word.Length is >= 2 and <= 40)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToArray(),
            MaximumCharacters = Math.Clamp(request.MaximumPromptCharacters / 5, 256, 8000),

            IncludeCheckpoint = false,

            ProcessingMode = request.ProcessingMode,

            MaximumSensitivity = request.MaximumSensitivity,

            AllowExternalProcessing =
                request.AllowExternalProcessing
        };

        var context = await _memoryContextBuilder.BuildAsync(
            contextRequest,
            cancellationToken);

        if (context.Scope != request.Scope)
        {
            throw new UnauthorizedAccessException(
                "メモリの所属範囲が一致しません。");
        }

        return request with
        {
            Memory = context
        };
    }
}

using System.Security.Cryptography;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Application.Services.Writing;

/// <summary>
/// スプレッドシートへの書き込み計画を生成する
/// </summary>
public sealed class SpreadsheetWritePlanner
{
    private const int MaximumCellCharacters = 32767;

    public async Task<SpreadsheetWritePlan> CreateAsync(
        SpreadsheetWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        cancellationToken.ThrowIfCancellationRequested();

        ValidateRequest(request);

        var sourcePath = Path.GetFullPath(
            request.SourceFilePath);

        var outputPath = Path.GetFullPath(
            request.OutputFilePath);

        ValidatePaths(sourcePath, outputPath);

        var operations = BuildOperations(
            request,
            cancellationToken);

        await using var stream = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);

        var hash = await SHA256.HashDataAsync(
            stream,
            cancellationToken);

        return new SpreadsheetWritePlan
        {
            Scope = request.Scope,

            TemplateId = request.TemplateId,

            GenerationId = request.Generation.Id,

            SourceFilePath = sourcePath,

            OutputFilePath = outputPath,

            SourceFileHash = Convert.ToHexString(hash),

            Operations = operations,
            CopyWithoutChanges = request.TemplateTypedValues && operations.Count == 0,

            AllowOverwriteExistingCells =
                request.AllowOverwriteExistingCells
        };
    }

    /// <summary>
    /// 書き込み要求を検証する
    /// </summary>
    private static void ValidateRequest(
        SpreadsheetWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Scope);

        ArgumentNullException.ThrowIfNull(request.Template);

        ArgumentNullException.ThrowIfNull(request.Generation);

        ArgumentNullException.ThrowIfNull(
            request.ApprovedFields);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            request.TemplateId);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            request.SourceFilePath);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            request.OutputFilePath);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            request.Template.TargetSheetName);

        if (request.Scope != request.Generation.Scope)
        {
            throw new UnauthorizedAccessException(
                "生成結果の所属範囲が一致しません。");
        }

        if (!string.Equals(
            request.TemplateId,
            request.Generation.TemplateId,
            StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "テンプレートIDが一致しません。");
        }

        if (!request.TemplateTypedValues && request.ApprovedFields.Count == 0)
        {
            throw new InvalidDataException(
                "承認済み項目数が正しくありません。");
        }
    }

    /// <summary>
    /// ファイルパスを検証する
    /// </summary>
    private static void ValidatePaths(
        string sourcePath,
        string outputPath)
    {
        if (string.Equals(
            sourcePath,
            outputPath,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "元のファイルを上書きすることはできません。");
        }

        if (!string.Equals(
                Path.GetExtension(sourcePath),
                ".xlsx",
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                Path.GetExtension(outputPath),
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

        if (File.Exists(outputPath))
        {
            throw new IOException(
                "出力先のファイルが既に存在します。");
        }
    }

    /// <summary>
    /// 承認済み項目から書き込み操作を生成する
    /// </summary>
    private static IReadOnlyList<CellWriteOperation>
        BuildOperations(
            SpreadsheetWriteRequest request,
            CancellationToken cancellationToken)
    {
        var templateFields = request.Template
            .GetAllFields()
            .ToDictionary(
                field => field.Id,
                StringComparer.Ordinal);

        var generatedIds = request.Generation.Fields
            .Select(field => field.FieldId)
            .ToHashSet(StringComparer.Ordinal);

        var approvedIds = new HashSet<string>(
            StringComparer.Ordinal);

        var positions = new HashSet<(int Row, int Column)>();

        var operations = new List<CellWriteOperation>();

        foreach (var approved in request.ApprovedFields)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArgumentNullException.ThrowIfNull(approved);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                approved.FieldId);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                approved.Value);

            if (!approvedIds.Add(approved.FieldId))
            {
                throw new InvalidDataException(
                    "承認済み項目が重複しています。");
            }

            if (!request.TemplateTypedValues && !generatedIds.Contains(approved.FieldId))
            {
                throw new InvalidDataException(
                    "生成されていない項目が指定されています。");
            }

            if (!templateFields.TryGetValue(
                approved.FieldId,
                out var field))
            {
                throw new InvalidDataException(
                    "テンプレートに存在しない項目です。");
            }

            if (!field.Range.Contains(approved.Position) ||
                (request.TemplateTypedValues && field.Range.Start != approved.Position))
            {
                throw new InvalidDataException(
                    "許可された書き込み範囲外です。");
            }

            var row = approved.Position.Row;

            var column = approved.Position.Column;

            if (row < 1 || row > 1048576 ||
                column < 1 || column > 16384)
            {
                throw new InvalidDataException(
                    "セルの位置が正しくありません。");
            }

            if (!positions.Add((row, column)))
            {
                throw new InvalidDataException(
                    "書き込み先のセルが重複しています。");
            }

            if (approved.Value.Length >
                MaximumCellCharacters)
            {
                throw new InvalidDataException(
                    "セルの文字数が上限を超えています。");
            }

            operations.Add(new CellWriteOperation
            {
                FieldId = approved.FieldId,

                SheetName =
                    request.Template.TargetSheetName,

                Position = approved.Position,

                Value = request.TemplateTypedValues
                    ? TemplateCellValue.Normalize(approved.Value, field, System.Globalization.CultureInfo.InvariantCulture)
                    : approved.Value,
                DataType = request.TemplateTypedValues ? field.DataType : null
            });
        }

        return operations.AsReadOnly();
    }
}

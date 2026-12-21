using System.Security.Cryptography;
using ClosedXML.Excel;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Infrastructure.Excel;

/// <summary>
/// ClosedXMLを使用したスプレッドシート書き込み処理
/// </summary>
public sealed class ClosedXmlSpreadsheetWriter
    : ISpreadsheetWriter
{
    public Task<SpreadsheetWriteResult> WriteAsync(
        SpreadsheetWritePlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        return Task.Run(
            () => Write(plan, cancellationToken),
            cancellationToken);
    }

    private static SpreadsheetWriteResult Write(
        SpreadsheetWritePlan plan,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sourcePath = Path.GetFullPath(
            plan.SourceFilePath);

        var outputPath = Path.GetFullPath(
            plan.OutputFilePath);

        ValidatePlan(plan, sourcePath, outputPath);

        var directory = Path.GetDirectoryName(outputPath)
            ?? throw new InvalidOperationException(
                "出力先が正しくありません。");

        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException(
                "出力先のフォルダーが存在しません。");
        }

        var temporaryPath = Path.Combine(
            directory,
            $".{Guid.NewGuid():N}.tmp.xlsx");

        try
        {
            // 元ファイルを読み取り専用で開く
            using var sourceStream = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);

            ValidateSourceHash(
                sourceStream,
                plan.SourceFileHash);

            sourceStream.Position = 0;

            if (plan.CopyWithoutChanges)
            {
                using var destination = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                sourceStream.CopyTo(destination);
            }
            else
            {
                using var workbook =
                    new XLWorkbook(sourceStream);

                // 全項目を検証してから書き込む
                ValidateOperations(
                    workbook,
                    plan,
                    cancellationToken);

                foreach (var operation in plan.Operations)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var worksheet = workbook.Worksheet(
                        operation.SheetName);

                    var cell = worksheet.Cell(
                        operation.Position.Row,
                        operation.Position.Column);

                    // 数式として解釈せず、文字列として保存する
                    cell.Value = XLCellValue.FromObject(
                        TemplateCellValue.ToNative(operation.Value, operation.DataType));
                }

                cancellationToken.ThrowIfCancellationRequested();

                workbook.SaveAs(temporaryPath);
                WorksheetDrawingPreserver.Restore(sourceStream, temporaryPath, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 既存ファイルを上書きしない
            File.Move(
                temporaryPath,
                outputPath,
                overwrite: false);

            return new SpreadsheetWriteResult
            {
                PlanId = plan.Id,

                OutputFilePath = outputPath,

                WrittenCellCount =
                    plan.Operations.Count
            };
        }
        finally
        {
            // 異常終了時に一時ファイルを削除する
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    /// <summary>
    /// 書き込み計画を検証する
    /// </summary>
    private static void ValidatePlan(
        SpreadsheetWritePlan plan,
        string sourcePath,
        string outputPath)
    {
        ArgumentNullException.ThrowIfNull(plan.Operations);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            plan.SourceFileHash);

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

        if (File.Exists(outputPath))
        {
            throw new IOException(
                "出力先のファイルが既に存在します。");
        }

        if ((plan.Operations.Count == 0) != plan.CopyWithoutChanges)
        {
            throw new InvalidDataException(
                "書き込み操作数が正しくありません。");
        }
    }

    /// <summary>
    /// 元ファイルの変更を検出する
    /// </summary>
    private static void ValidateSourceHash(
        Stream stream,
        string expectedHash)
    {
        var actualHash = Convert.ToHexString(
            SHA256.HashData(stream));

        if (!string.Equals(
            expectedHash,
            actualHash,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "元のファイルが変更されています。");
        }
    }

    /// <summary>
    /// 書き込み対象のセルを検証する
    /// </summary>
    private static void ValidateOperations(
        XLWorkbook workbook,
        SpreadsheetWritePlan plan,
        CancellationToken cancellationToken)
    {
        var positions = new HashSet<
            (string Sheet, int Row, int Column)>();

        foreach (var operation in plan.Operations)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ArgumentNullException.ThrowIfNull(operation);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                operation.SheetName);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                operation.Value);

            var row = operation.Position.Row;

            var column = operation.Position.Column;

            if (row < 1 || row > 1048576 ||
                column < 1 || column > 16384)
            {
                throw new InvalidDataException(
                    "セルの位置が正しくありません。");
            }

            if (operation.Value.Length > 32767)
            {
                throw new InvalidDataException(
                    "セルの文字数が上限を超えています。");
            }

            if (!positions.Add((
                operation.SheetName.ToUpperInvariant(),
                row,
                column)))
            {
                throw new InvalidDataException(
                    "書き込み先のセルが重複しています。");
            }

            if (!workbook.Worksheets.TryGetWorksheet(
                operation.SheetName,
                out var worksheet))
            {
                throw new InvalidDataException(
                    "対象シートが存在しません。");
            }

            if (worksheet.Visibility !=
                XLWorksheetVisibility.Visible)
            {
                throw new UnauthorizedAccessException(
                    "非表示シートには書き込めません。");
            }

            if (worksheet.IsProtected)
            {
                throw new UnauthorizedAccessException(
                    "保護されたシートには書き込めません。");
            }

            var cell = worksheet.Cell(row, column);

            if (cell.HasFormula)
            {
                throw new InvalidOperationException(
                    "数式セルには書き込めません。");
            }

            ValidateMergedCell(
                worksheet,
                row,
                column);

            if (!plan.AllowOverwriteExistingCells &&
                !cell.IsEmpty())
            {
                throw new InvalidOperationException(
                    "既存のセルには書き込めません。");
            }
        }
    }

    /// <summary>
    /// 結合セルの左上以外への書き込みを禁止する
    /// </summary>
    private static void ValidateMergedCell(
        IXLWorksheet worksheet,
        int row,
        int column)
    {
        foreach (var range in worksheet.MergedRanges)
        {
            var first = range.RangeAddress.FirstAddress;

            var last = range.RangeAddress.LastAddress;

            var contains =
                row >= first.RowNumber &&
                row <= last.RowNumber &&
                column >= first.ColumnNumber &&
                column <= last.ColumnNumber;

            if (!contains)
            {
                continue;
            }

            if (row != first.RowNumber ||
                column != first.ColumnNumber)
            {
                throw new InvalidOperationException(
                    "結合セルの左上以外には書き込めません。");
            }

            return;
        }
    }
}

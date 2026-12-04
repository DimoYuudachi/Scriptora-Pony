using ClosedXML.Excel;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Tests.Workflow;

internal static class WorkflowTestFactory
{
    public static MemoryScope CreateScope()
    {
        return new MemoryScope(
            "user001",
            "workspace");
    }

    public static void CreateWorkbook(string path)
    {
        using var workbook = new XLWorkbook();

        var sheet = workbook.AddWorksheet("Report");

        sheet.Cell("A1").Value = "業務報告";

        sheet.Cell("A2").Value = "成果";

        sheet.Cell("B2").Style.Font.Bold = true;

        workbook.SaveAs(path);
    }

    public static ContentGenerationRequest CreateRequest()
    {
        return new ContentGenerationRequest
        {
            Scope = CreateScope(),

            TemplateId = "template001",

            TargetDate = new DateOnly(2026, 12, 1),

            Template = new TemplateDefinition
            {
                Name = "テスト",

                DocumentType = "report",

                TargetSheetName = "Report",

                Sections = new[]
                {
                    new TemplateSection
                    {
                        Id = "section001",

                        Name = "業務報告",

                        Fields = new[]
                        {
                            new TemplateField
                            {
                                Id = "achievement",

                                Name = "成果",

                                Range = new CellRange(
                                    new CellPosition(2, 2),
                                    new CellPosition(2, 2))
                            }
                        }
                    }
                }
            },

            TargetFieldIds = new[]
            {
                "achievement"
            },

            Facts = new[]
            {
                new GenerationFact
                {
                    Id = "fact001",

                    Content = "SQLを学習した。"
                }
            }
        };
    }

    public static ContentGenerationResult CreateGeneration(
        ContentGenerationRequest request)
    {
        return new ContentGenerationResult
        {
            Scope = request.Scope,

            TemplateId = request.TemplateId,

            TargetDate = request.TargetDate,

            ModelName = "test-model",

            Fields = new[]
            {
                new GeneratedFieldValue
                {
                    FieldId = "achievement",

                    Value = "SQLを学習した。",

                    EvidenceIds = new[]
                    {
                        "fact001"
                    }
                }
            }
        };
    }

    public static WorkflowExportRequest CreateExportRequest(
        WorkflowDraft draft,
        string outputPath)
    {
        return new WorkflowExportRequest
        {
            Scope = draft.Scope,

            Draft = draft,

            OutputFilePath = outputPath,

            ApprovedFields = new[]
            {
                new ApprovedFieldValue
                {
                    FieldId = "achievement",

                    Position = new CellPosition(2, 2),

                    Value = "SQLの基礎を学習した。"
                }
            }
        };
    }

    internal sealed class StubContentGenerator
        : IContentGenerator
    {
        public int CallCount { get; private set; }

        public Func<
            ContentGenerationRequest,
            ContentGenerationResult>? Handler
        {
            get;
            set;
        }

        public Task<ContentGenerationResult> GenerateAsync(
            ContentGenerationRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            CallCount++;

            var result = Handler is null
                ? CreateGeneration(request)
                : Handler(request);

            return Task.FromResult(result);
        }
    }

    internal sealed class StubSpreadsheetWriter
        : ISpreadsheetWriter
    {
        public int CallCount { get; private set; }

        public SpreadsheetWritePlan? LastPlan
        {
            get;
            private set;
        }

        public Task<SpreadsheetWriteResult> WriteAsync(
            SpreadsheetWritePlan plan,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            CallCount++;

            LastPlan = plan;

            return Task.FromResult(
                new SpreadsheetWriteResult
                {
                    PlanId = plan.Id,

                    OutputFilePath = plan.OutputFilePath,

                    WrittenCellCount =
                        plan.Operations.Count
                });
        }
    }
}
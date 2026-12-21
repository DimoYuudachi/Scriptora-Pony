using Microsoft.Extensions.DependencyInjection;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.History;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Application.Services.Writing;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Desktop.ViewModels;
using OjtAssistant.Infrastructure.Excel;
using OjtAssistant.Infrastructure.Storage;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage.Templates;
using System.IO;
using OjtAssistant.Infrastructure.AI;
using OjtAssistant.Core.Models.Memory;
using System.Net.Http;
using OjtAssistant.Application.Services.Templates;

namespace OjtAssistant.Desktop.Configuration;

/// <summary>
/// アプリケーションの依存関係を登録する
/// </summary>
internal static class ServiceRegistration
{
    public static IServiceCollection AddApplicationServices(
        this IServiceCollection services)
    {
        var dataDirectory = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "OjtAssistant");

        // Excel読み込み・書き込み
        services.AddSingleton<ISpreadsheetReader,
            ClosedXmlSpreadsheetReader>();

        services.AddSingleton<ISpreadsheetWriter,
            ClosedXmlSpreadsheetWriter>();

        services.AddSingleton<SpreadsheetWritePlanner>();

        // 長期記憶ストレージ
        services.AddSingleton(new MemoryStorageOptions
        {
            RootDirectory = Path.Combine(
                dataDirectory,
                "Memory")
        });

        services.AddSingleton<JsonMemoryStore>();

        services.AddSingleton<IMemoryStore>(provider =>
            provider.GetRequiredService<JsonMemoryStore>());

        services.AddSingleton<IMemoryVersionStore>(provider =>
            provider.GetRequiredService<JsonMemoryStore>());

        services.AddSingleton<IMemoryDocumentExporter,
            MemoryDocumentExporter>();

        // ワークフローチェックポイント
        services.AddSingleton<IWorkflowCheckpointStore>(
            _ => new JsonWorkflowCheckpointStore(
                Path.Combine(
                    dataDirectory,
                    "Workflow")));

        services.AddSingleton<WorkflowRecoveryService>();

        // 履歴分析
        services.AddSingleton<IHistoricalExampleExtractor,
            HistoricalExampleExtractor>();

        services.AddSingleton<HistoricalExampleAnalyzer>();

        // テンプレート分析
        services.AddTransient<ITemplateAnalyzer, AiTemplateAnalyzer>();
        services.AddSingleton<ITemplateAnalysisCache, JsonTemplateAnalysisCache>();
        services.AddSingleton<ITemplateLearningBatchStore, JsonTemplateLearningBatchStore>();
        services.AddSingleton<ITemplateRegistry, JsonTemplateRegistry>();
        services.AddTransient(provider => new CachedTemplateAnalysisService(
            provider.GetRequiredService<ITemplateAnalysisCache>(),
            () => provider.GetRequiredService<ITemplateAnalyzer>()));
        services.AddTransient<TemplateLearningService>();
        services.AddTransient(provider => new TemplateHistoryBatchLearning(
            provider.GetRequiredService<ITemplateLearningBatchStore>(),
            (IMemoryAnalysisLock)provider.GetRequiredService<IMemoryStore>(),
            () => provider.GetRequiredService<IAiProvider>()));
        services.AddTransient<TemplateBatchMemoryReviewService>();

        // AI生成処理
        services.AddSingleton<GenerationPromptBuilder>();

        services.AddSingleton<GenerationResponseParser>();

        // 長期記憶管理
        services.AddSingleton<MemoryAccessPolicy>();

        services.AddSingleton<MemoryRelevanceScorer>();

        services.AddSingleton<MemoryRetriever>();
        services.AddSingleton<IMemoryRetriever>(provider => provider.GetRequiredService<MemoryRetriever>());

        services.AddSingleton<IMemoryContextBuilder, MemoryContextBuilder>();

        services.AddSingleton<MemoryCandidateValidator>();

        services.AddSingleton<MemoryUpdateService>();

        services.AddSingleton<MemoryReviewService>();

        // AI関連のサービス
        services.AddTransient(provider =>
        {
            var mode = provider.GetRequiredService<AiSettings>().GetProcessingMode();
            return new AiMemoryExtractor(provider.GetRequiredService<IAiProvider>(),
                provider.GetRequiredService<MemoryCandidateValidator>(), mode,
                allowExternalProcessing: mode == MemoryProcessingMode.ExternalAi);
        });
        services.AddTransient<IMemoryExtractor>(provider => provider.GetRequiredService<AiMemoryExtractor>());
        services.AddTransient(provider => new TemplateHistoryMemoryService(
            provider.GetRequiredService<IMemoryStore>(), provider.GetRequiredService<TemplateLearningService>(),
            () => provider.GetRequiredService<AiMemoryExtractor>(), provider.GetRequiredService<ITemplateLearningBatchStore>()));
        services.AddSingleton<TemplateMemoryAccessService>();
        services.AddSingleton<TemplateMemoryMigrationService>();

        services.AddTransient<WorkflowMemoryService>();
        services.AddTransient<SourceMemoryLearningService>();
        services.AddTransient(provider => new WeeklyHistoryMemoryService(
            provider.GetRequiredService<IMemoryStore>(), provider.GetRequiredService<SourceMemoryLearningService>(), reportBatchSize: 3));

        services.AddTransient<WeeklyDocumentWorkflow>();
        services.AddTransient<IDocumentCreationWorkflow>(provider => provider.GetRequiredService<WeeklyDocumentWorkflow>());
        services.AddTransient<TemplateDocumentWorkflow>();
        services.AddTransient<WorkbookPublisher>();
        services.AddTransient(provider => new TemplateExportMemoryLearner(
            provider.GetRequiredService<IMemoryStore>(), provider.GetRequiredService<IWorkflowCheckpointStore>(),
            () => provider.GetRequiredService<AiMemoryExtractor>()));
        services.AddTransient<IDocumentWorkflowService,
            DocumentWorkflowService>();

        // HTTPクライアント管理
        services.AddHttpClient();

        // AI接続設定
        services.AddSingleton<AiSettings>();
        services.AddSingleton<UiPreferences>();
        services.AddSingleton<ChatGptSession>();

        services.AddTransient<AiProviderOptions>(provider =>
            provider.GetRequiredService<AiSettings>()
                .GetOptions());

        services.AddSingleton<AiSettingsViewModel>();

        // AI通信サービス
        services.AddTransient<IAiProvider>(provider =>
        {
            var settings =
                provider.GetRequiredService<AiSettings>();

            if (settings.UseChatGpt)
            {
                return new ModelReportingAiProvider(new RefreshingChatGptProvider(
                    provider.GetRequiredService<ChatGptSession>(), settings), settings,
                    AiConnectionMethod.ChatGpt, settings.ModelContextVersion);
            }

            var factory =
                provider.GetRequiredService<IHttpClientFactory>();

            return new ModelReportingAiProvider(new OpenAiCompatibleProvider(
                factory.CreateClient(), settings.GetOptions()), settings,
                AiConnectionMethod.ApiKey, settings.ModelContextVersion);
        });

        // AI文書生成サービス
        services.AddTransient<IContentGenerator>(provider =>
        {
            var settings =
                provider.GetRequiredService<AiSettings>();

            var processingMode = settings.GetProcessingMode();

            return new AiContentGenerator(
                provider.GetRequiredService<IAiProvider>(),
                provider.GetRequiredService<GenerationPromptBuilder>(),
                provider.GetRequiredService<GenerationResponseParser>(),
                processingMode);
        });
        // UI
        services.AddSingleton<MainWindowViewModel>();

        services.AddSingleton<MainWindow>();

        return services;
    }
}



using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Desktop.Resources;
using OjtAssistant.Application.Services.Generation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Documents;
using Microsoft.Extensions.DependencyInjection;
using OjtAssistant.Desktop.Configuration;
using System.Windows;
using OjtAssistant.Desktop.Views;
using OjtAssistant.Desktop.Controls;

namespace OjtAssistant.Desktop.ViewModels;

/// <summary>
/// メイン画面のViewModel
/// </summary>
public sealed partial class MainWindowViewModel
    : ObservableObject
{
    private readonly ISpreadsheetReader _reader;
    private readonly IServiceProvider _serviceProvider;
    private readonly AiSettings _aiSettings;

    public string FileName => string.IsNullOrWhiteSpace(FilePath) ? UiText.Get("Message.001") : System.IO.Path.GetFileName(FilePath);
    public string FileButton => string.IsNullOrWhiteSpace(FilePath) ? UiText.Get("Message.002") : UiText.Get("Message.003");
    public string ConnectionName => _aiSettings.UseChatGpt ? "ChatGPT" : _aiSettings.HasApiSettings ? "API" : UiText.Get("Message.004");
    public string ConnectionDescription => _aiSettings.UseChatGpt
        ? _aiSettings.IsChatGptSignedIn ? UiText.Get("Message.005") : UiText.Get("Message.006")
        : _aiSettings.HasApiSettings ? UiText.Get("Message.007") : UiText.Get("Message.008");
    public StatusState ConnectionLight => _aiSettings.IsConfigured ? StatusState.Success : StatusState.Warning;
    public bool IsAiReady => _aiSettings.IsConfigured;
    public bool IsFileReady => !IsBusy && Document is not null;
    public bool IsWeekReady => !IsBusy && Document is not null && SelectedSheet is { IsHidden: false };
    public bool ShowRequirements => !IsFileReady || !IsAiReady || !IsWeekReady;

    private void RefreshRequirements()
    {
        OnPropertyChanged(nameof(IsAiReady));
        OnPropertyChanged(nameof(IsWeekReady));
        OnPropertyChanged(nameof(IsFileReady));
        OnPropertyChanged(nameof(ShowRequirements));
        OpenDocumentCreationCommand.NotifyCanExecuteChanged();
    }

    public void RefreshConnection()
    {
        if (NeedsAiConnection && _aiSettings.IsConfigured)
        {
            NeedsAiConnection = false;
            GenerationMessage = string.Empty;
        }
        OnPropertyChanged(nameof(ConnectionName));
        OnPropertyChanged(nameof(ConnectionDescription));
        OnPropertyChanged(nameof(ConnectionLight));
        RefreshRequirements();
    }

    partial void OnFilePathChanged(string value)
    {
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(FileButton));
    }

    [ObservableProperty]
    private bool fileLoadedSuccessfully;

    [ObservableProperty]
    private string generationMessage = string.Empty;

    [ObservableProperty]
    private bool needsAiConnection;

    [ObservableProperty]
    private string filePath = string.Empty;

    [ObservableProperty]
    private string statusMessage = string.Empty;

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private SpreadsheetDocument? document;

    [ObservableProperty]
    private DocumentSheet? selectedSheet;

    [ObservableProperty]
    private IReadOnlyList<DocumentSheet> sheets =
        Array.Empty<DocumentSheet>();

    public MainWindowViewModel(
        ISpreadsheetReader reader,
        IServiceProvider serviceProvider,
        AiSettings aiSettings)
    {
        _reader = reader
            ?? throw new ArgumentNullException(nameof(reader));

        _serviceProvider = serviceProvider
            ?? throw new ArgumentNullException(nameof(serviceProvider));

        _aiSettings = aiSettings
            ?? throw new ArgumentNullException(nameof(aiSettings));
        GenerationMessage = aiSettings.RestoreMessage ?? string.Empty;
    }

    /// <summary>
    /// 文書作成画面を開く
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenDocumentCreation), IncludeCancelCommand = true)]
    private async Task OpenDocumentCreationAsync(CancellationToken token)
    {
        if (IsBusy)
        {
            return;
        }

        if (Document is null ||
            SelectedSheet is null ||
            SelectedSheet.IsHidden)
        {
            GenerationMessage =
                UiText.Get("Message.013");

            return;
        }

        if (!_aiSettings.IsConfigured)
        {
            NeedsAiConnection = true;
            GenerationMessage = UiText.Get("Message.014");

            return;
        }

        try
        {
            GenerationMessage = string.Empty;
            NeedsAiConnection = false;
            var targets = AdditionalSheets.Where(item => item.Selected).Select(item => item.Name)
                .Prepend(SelectedSheet.Name).ToArray();
            var workflows = new List<IDocumentCreationWorkflow>();
            IsBusy = true;
            try
            {
                foreach (var target in targets)
                {
                    token.ThrowIfCancellationRequested();
                    var workflow = IsTemplateMode ? await PrepareTemplateAsync(target, token)
                        : _serviceProvider.GetRequiredService<IDocumentCreationWorkflow>();
                    if (workflow is null) return;
                    workflows.Add(workflow);
                }
            }
            finally { IsBusy = false; }

            var pages = workflows.Select((workflow, index) => new DocumentCreationViewModel(
                workflow, _serviceProvider.GetRequiredService<IMemoryStore>(),
                _serviceProvider.GetRequiredService<UiPreferences>(), _aiSettings, FilePath, targets[index])).ToArray();
            var window = new DocumentCreationWindow(pages, _serviceProvider.GetRequiredService<WorkbookPublisher>());
            window.Owner = System.Windows.Application.Current.MainWindow;

            using var backdrop = new ModalBackdrop(System.Windows.Application.Current.MainWindow);
            window.ShowDialog();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            GenerationMessage = UiText.Get("Message.044");
        }
        catch (Exception exception)
        {
            GenerationMessage = UiError.Message(exception, "Error.OpenDocument");
        }
    }

    /// <summary>
    /// Excelファイルを選択する
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSelectFile))]
    private async Task SelectFileAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = UiText.Get("Message.015"),

            Filter =
                UiText.Get("Message.016"),

            CheckFileExists = true,

            Multiselect = false
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await LoadFileAsync(dialog.FileName);
    }

    /// <summary>
    /// Excelファイルを非同期で読み込む
    /// </summary>
    private async Task LoadFileAsync(string path)
    {
        FileLoadedSuccessfully = false;
        GenerationMessage = string.Empty;
        NeedsAiConnection = false;
        IsBusy = true;
        FilePath = path;
        Document = null;
        Sheets = Array.Empty<DocumentSheet>();
        SelectedSheet = null;
        StatusMessage =
            UiText.Get("Message.017");

        try
        {
            // UIスレッドのブロックを防止する
            var result = await Task.Run(
                () => _reader.Read(path));

            Document = result;
            FileLoadedSuccessfully = true;

            var useTemplate = !result.Sheets.Any(sheet => !sheet.IsHidden && WeeklyReportLearner.IsWeeklySheet(sheet.Name));
            if (IsTemplateMode == useTemplate) RefreshSheetChoices();
            else IsTemplateMode = useTemplate;
            StatusMessage =
                UiText.Format("File.Loaded", Sheets.Count);

        }
        catch (Exception exception)
        {
            StatusMessage =
                UiError.Message(exception, "Error.FileRead");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 読み込み済みデータをクリアする
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanClear))]
    private void Clear()
    {
        FilePath = string.Empty;

        Document = null;
        FileLoadedSuccessfully = false;

        SelectedSheet = null;

        Sheets = Array.Empty<DocumentSheet>();
        StatusMessage = string.Empty;
        GenerationMessage = string.Empty;
        NeedsAiConnection = false;
    }

    private bool CanOpenDocumentCreation() => IsAiReady && IsWeekReady && (!IsTemplateMode || SelectedCandidate is not null && !IsMatching);

    partial void OnSelectedSheetChanged(DocumentSheet? value)
    {
        AdditionalSheets = value is null ? [] :
            Sheets.Where(sheet => sheet != value).Select(sheet => new ReferenceChoice(sheet.Name)).ToArray();
        foreach (var target in AdditionalSheets)
            target.PropertyChanged += (_, _) =>
            {
                if (target.Selected && References.FirstOrDefault(item => item.Name == target.Name) is { } reference)
                    reference.Selected = false;
            };
        References = IsTemplateMode && value is not null
            ? Sheets.Where(sheet => sheet != value).Select(sheet => new ReferenceChoice(sheet.Name)).ToArray() : [];
        foreach (var choice in References)
            choice.PropertyChanged += (_, _) =>
            {
                if (choice.Selected) AdditionalSheets.Single(item => item.Name == choice.Name).Selected = false;
                RefreshCandidates(false);
            };
        RefreshCandidates(true);
        RefreshRequirements();
    }

    private bool CanClear()
    {
        return !IsBusy && Document is not null;
    }

    private bool CanSelectFile() => !IsBusy;

    partial void OnIsBusyChanged(bool value)
    {
        SelectFileCommand.NotifyCanExecuteChanged();
        ClearCommand.NotifyCanExecuteChanged();
        RefreshRequirements();
    }

    partial void OnDocumentChanged(
        SpreadsheetDocument? value)
    {
        OnPropertyChanged(nameof(FileButton));
        ClearCommand.NotifyCanExecuteChanged();
        RefreshRequirements();
    }
}













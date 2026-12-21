using OjtAssistant.Application.Services.Templates;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Infrastructure.Storage;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using OjtAssistant.Desktop.Configuration;
using OjtAssistant.Desktop.ViewModels;
using OjtAssistant.Desktop.Views;
using OjtAssistant.Infrastructure.AI;
using OjtAssistant.Infrastructure.Excel;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.AI;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Infrastructure.Storage.Memory;
using OjtAssistant.Infrastructure.Storage.Templates;
using OjtAssistant.Desktop.Controls;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0)
        {
            var check = args[0] == "--independent-memory" ? IndependentMemoryCheck.RunAsync(args) : RealTemplateCheck.RunAsync(args);
            Environment.ExitCode = check.GetAwaiter().GetResult();
            return;
        }
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var file in new[] { "Theme.Retro", "Strings", "Styles.Retro" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary {
                Source = new Uri($"pack://application:,,,/OjtAssistant.Desktop;component/Resources/{file}.xaml") });
        app.Dispatcher.BeginInvoke(async () => {
            try { await Run(); Console.WriteLine("PASS: desktop session and UI checks"); }
            catch (Exception exception) { Console.WriteLine(exception); Environment.ExitCode = 1; }
            finally { app.Shutdown(); }
        });
        app.Run();
    }
    private static void VerifyMemoryReviewWindow()
    {
        var mapped = Guid.NewGuid();
        var suggested = Guid.NewGuid();
        var unresolved = Guid.NewGuid();
        var fields = new Dictionary<string, string> { ["approved-field"] = "記入項目" };
        var window = new TemplateMemoryReviewWindow([
            new(mapped, 2, "確認済み項目", ["参照"], "Mapped example", "Evidence", TemplateMemoryKind.HistoricalEvent),
            new(suggested, 0, "", ["参照 · R2C1"], "Suggested rule", "Evidence", TemplateMemoryKind.FieldRule,
                "approved-field", fields),
            new(unresolved, 0, "", ["参照 · 図形 3"], "Unresolved", "Evidence", TemplateMemoryKind.StableFact, null, fields)
        ]);
        using var watchdog = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var closeOnTimeout = watchdog.Token.Register(() => window.Dispatcher.BeginInvoke(new Action(window.Close)));
        window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(() =>
        {
            Descendants<Button>(window).Single(button => Equals(button.Content, "未選択をまとめて確認"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Descendants<Button>(window).Single(button => button.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        Check(window.ShowDialog() == true, "The consolidated memory review did not save.");
        Check(window.Choices.Select(choice => choice.EntryId).ToHashSet().SetEquals([mapped, suggested]) &&
            window.Choices.Single(choice => choice.EntryId == suggested).FieldId == "approved-field" &&
            window.Choices.All(choice => choice.PermittedUse is null),
            "Bulk confirmation assigned an unresolved field or granted reuse.");
        Console.WriteLine("PASS: consolidated memory review preserves suggested fields and defers unresolved sources");
    }

    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
    private static string FramePixels(ImageSource source)
    {
        var bitmap = new FormatConvertedBitmap((BitmapSource)source, PixelFormats.Pbgra32, null, 0);
        var stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        return Convert.ToBase64String(pixels);
    }

    private static AiSettings Settings(string path) => (AiSettings)Activator.CreateInstance(typeof(AiSettings),
        BindingFlags.Instance | BindingFlags.NonPublic, null, [path], null)!;
    private static ChatGptTokens Tokens(int minutes) => new() {
        AccessToken = "test-access", RefreshToken = "test-refresh", IdToken = "test-retained-id", TokenType = "Bearer",
        Scope = "openid offline_access chatgpt.tokens.use.direct", ClientId = "oaiapp_persisted", Subject = "test-account",
        Email = "test@example.invalid", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(minutes)
    };
    private static async Task Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "OjtAssistant.SessionChecks-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            VerifyMemoryReviewWindow();
            var invalidProfile = Path.Combine(root, "invalid-profile.bin");
            var protectedNull = System.Security.Cryptography.ProtectedData.Protect(
                "null"u8.ToArray(), null, System.Security.Cryptography.DataProtectionScope.CurrentUser);
            File.WriteAllBytes(invalidProfile, protectedNull);
            var recoveredSettings = Settings(invalidProfile);
            Check(!recoveredSettings.IsConfigured && !string.IsNullOrWhiteSpace(recoveredSettings.RestoreMessage),
                "A profile containing JSON null prevented settings recovery");
            Check(File.ReadAllBytes(invalidProfile).SequenceEqual(protectedNull), "Profile recovery overwrote the damaged file");

            using (var activity = new GenerationActivity(new UiPreferences()))
            {
                var advance = typeof(GenerationActivity).GetMethod("UpdateWaitingMessage", BindingFlags.NonPublic | BindingFlags.Instance)!;
                activity.Start();
                activity.Generating();
                advance.Invoke(activity, [6d]);
                var alternate = activity.Message;
                advance.Invoke(activity, [12d]);
                Check(activity.Message != alternate, "Draft text did not rotate");
                advance.Invoke(activity, [30d]);
                var waiting = activity.Message;
                advance.Invoke(activity, [36d]);
                Check(activity.Message != waiting, "Long wait text froze");
                advance.Invoke(activity, [42d]);
                Check(activity.Message == waiting, "Long wait text did not cycle");
                activity.Synchronizing();
                advance.Invoke(activity, [6d]);
                var syncing = activity.Message;
                advance.Invoke(activity, [12d]);
                Check(activity.Message != syncing, "File text did not cycle");
                activity.Cancelling();
                var stopped = activity.Message;
                advance.Invoke(activity, [60d]);
                Check(activity.Message == stopped, "Cancellation text was overwritten");
            }

            var horse = new HorseAnimation { State = GenerationState.Running, Animate = true };
            var stage = new Window { Content = horse, Width = 420, Height = 230, ShowInTaskbar = false };
            stage.Show();
            var sprite = horse.Children.OfType<Image>().Single();
            var frames = new HashSet<string>();
            for (var sampleIndex = 0; sampleIndex < 12; sampleIndex++) { await Task.Delay(50); frames.Add(FramePixels(sprite.Source)); }
            Check(frames.Count >= 2, "Horse sprite does not change frames while running");
            horse.Animate = false;
            var stillFrame = sprite.Source;
            await Task.Delay(250);
            Check(ReferenceEquals(stillFrame, sprite.Source), "Animation-off does not stop the sprite");
            horse.Animate = true;
            frames.Clear();
            for (var sampleIndex = 0; sampleIndex < 8; sampleIndex++) { await Task.Delay(50); frames.Add(FramePixels(sprite.Source)); }
            Check(frames.Count >= 2, "Animation does not restart after enabling");
            horse.State = GenerationState.LongWait;
            frames.Clear();
            for (var sampleIndex = 0; sampleIndex < 8; sampleIndex++) { await Task.Delay(50); frames.Add(FramePixels(sprite.Source)); }
            Check(frames.Count >= 2, "Long-wait eating animation is frozen");
            stage.Hide(); stage.Show();
            horse.State = GenerationState.Running;
            frames.Clear();
            for (var sampleIndex = 0; sampleIndex < 8; sampleIndex++) { await Task.Delay(50); frames.Add(FramePixels(sprite.Source)); }
            Check(frames.Count >= 2, "Horse does not resume after hide/show");
            stage.Close();
            Console.WriteLine("PASS: horse changes real sprite frames, stops when disabled, resumes when enabled");
            var errorType = typeof(AiSettings).Assembly.GetType("OjtAssistant.Desktop.Resources.UiError")!;
            string Describe(Exception error, string context, bool? chatGpt = null) =>
                (string)errorType.GetMethod("Message", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [error, context, chatGpt])!;
            string Text(string key) => (string)System.Windows.Application.Current.FindResource(key);
            Check(Describe(new AiProviderException("private diagnostic", HttpStatusCode.Unauthorized), "Error.ConnectionTest", false)
                == Text("Error.ApiCredentials"), "API credential error incorrectly asks for ChatGPT login");
            Check(Describe(new HttpRequestException("private diagnostic", null, HttpStatusCode.Unauthorized), "Error.Generate", true)
                == Text("Error.LoginExpired"), "ChatGPT authentication error is not actionable");
            Check(Describe(new HttpRequestException("private diagnostic", null, HttpStatusCode.ServiceUnavailable), "Error.Generate", true)
                == Text("Error.AiBusy"), "Temporary server error incorrectly asks for login");
            Check(Describe(new IOException("private diagnostic", unchecked((int)0x80070020)), "Error.FileExport")
                == Text("Error.FileInUse"), "Locked file message is incorrect");
            Check(Describe(new IOException("private diagnostic"), "Error.FileExport") == Text("Error.FileExport"),
                "Other IO errors incorrectly claim file locking");
            Check(Describe(new UnauthorizedAccessException("private diagnostic"), "Error.FileExport") == Text("Error.FileAccess"),
                "File access error incorrectly asks for login");
            Check(!Describe(new InvalidDataException("private diagnostic"), "Error.Generate").Contains("private diagnostic"),
                "Internal validation text leaks into UI");
            Console.WriteLine("PASS: Japanese error messages distinguish API key, ChatGPT login, service outage, file locking and access");
            var profile = Path.Combine(root, "connection.bin");
            var settings = Settings(profile);
            settings.ApplyChatGpt(Tokens(60), "test-model");
            var memoryOwner = settings.MemoryUserId;
            var handler = new Handler();
            var clients = new Factory(handler);
            var resumed = await new ChatGptSession(Settings(profile), clients).TryResumeAsync();
            Check(resumed?.ClientId == "oaiapp_persisted" && handler.Refreshes == 0, "Fresh session did not resume locally");
            var vm = new AiSettingsViewModel(Settings(profile), clients);
            await vm.SignInChatGptCommand.ExecuteAsync(null);
            Check(vm.IsChatGptSignedIn && handler.Refreshes == 0, "Ordinary connect did not reuse valid credentials");

            settings.ApplyChatGpt(Tokens(0) with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(20) }, "test-model");
            var sessions = Enumerable.Range(0, 8).Select(_ => new ChatGptSession(Settings(profile), clients)).ToArray();
            var renewed = await Task.WhenAll(sessions.Select(session => session.TryResumeAsync()));
            Check(handler.Refreshes == 1, "Concurrent app instances rotated the same token more than once");
            Check(renewed.All(token => token?.RefreshToken == "test-rotated"), "Waiters did not reload rotated credentials");
            var reloaded = Settings(profile);
            Check(reloaded.GetChatGptTokens().RefreshToken == "test-rotated", "Replacement refresh token was not persisted");
            Check(reloaded.ChatGptRegistration?.Email == "test@example.invalid", "Account mapping lost after restart");
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(profile)).Contains("test-rotated"), "Credentials were not DPAPI-protected");
            Console.WriteLine("PASS: cached login, restart, DPAPI storage, serialized rotation across 8 settings instances");

            await CheckUnauthorizedRetryAsync(reloaded, clients, handler);
            handler.Error = "temporarily_unavailable";
            try { await new ChatGptSession(reloaded, clients).TryResumeAsync(forceRefresh: true); throw new Exception("Expected refresh failure"); }
            catch (ChatGptOAuthException) { }
            Check(Settings(profile).GetChatGptTokens().RefreshToken == "test-rotated", "Transient failure deleted credentials");
            handler.Error = "invalid_grant";
            Check(await new ChatGptSession(reloaded, clients).TryResumeAsync(forceRefresh: true) is null, "Invalid grant did not end local session");
            var signedOut = Settings(profile);
            Check(!signedOut.IsChatGptSignedIn && signedOut.ChatGptRegistration?.ClientId == "oaiapp_persisted", "Terminal refresh failure lost registered client");
            handler.Error = null;
            signedOut.ApplyChatGpt(Tokens(60), "test-model");
            Check(await new ChatGptSession(signedOut, clients).SignOutAsync(), "Session revocation failed");
            var afterLogout = Settings(profile);
            Check(!afterLogout.IsChatGptSignedIn && afterLogout.ChatGptRegistration?.ClientId == "oaiapp_persisted" && handler.Revocations == 1,
                "Logout deleted registration or failed to revoke");
            Check(afterLogout.MemoryUserId == memoryOwner, "Logout changed the memory owner");
            afterLogout.Apply(new AiProviderOptions { Endpoint = new Uri("http://127.0.0.1:1234/v1"), ModelName = "mock" });
            Check(Settings(profile).MemoryUserId == memoryOwner, "Switching to API lost the memory owner");
            Console.WriteLine("PASS: temporary error preserves session, invalid grant preserves client, logout revokes and retains mapping");

            settings.ApplyChatGpt(Tokens(60), "test-model");
            using var services = new ServiceCollection().BuildServiceProvider();
            var prefs = (UiPreferences)Activator.CreateInstance(typeof(UiPreferences), BindingFlags.Instance | BindingFlags.NonPublic,
                null, [Path.Combine(root, "appearance.json")], null)!;
            var mainVm = new MainWindowViewModel(new ClosedXmlSpreadsheetReader(), services, settings);
            var main = new OjtAssistant.Desktop.MainWindow(mainVm, new AiSettingsViewModel(settings, clients), prefs) { ShowInTaskbar = false };
            main.Show(); main.UpdateLayout();
            Check(main.FindName("AiConnectionStatus") is Border { Focusable: false }, "AI status is still an interactive button");
            Check(!Descendants<TextBlock>(main).Any(text => text.Text is "○ Excelファイルを選択" or "○ 対象の週を選択"), "Deleted checklist remains");
            var sample = Path.Combine(Directory.GetCurrentDirectory(), "OjtAssistant.Tests/TestData/OjtSample.xlsx");
            await (Task)typeof(MainWindowViewModel).GetMethod("LoadFileAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(mainVm, [sample])!;
            Check(mainVm.SelectedSheet == mainVm.Sheets.OrderBy(sheet => sheet.Name, StringComparer.Ordinal).Last(), "Latest week not selected");
            Check(mainVm.AdditionalSheets.Count == mainVm.Sheets.Count - 1 &&
                mainVm.AdditionalSheets.All(item => item.Name != mainVm.SelectedSheet!.Name), "Weekly targets overlap");
            var config = new AiSettingsWindow(new AiSettingsViewModel(settings, clients), prefs) { Owner = main, ShowInTaskbar = false };
            config.Show(); config.UpdateLayout();
            Check(main.Title == AppBrand.ProductName && main.Icon is not null, "Main window branding is missing");
            var aboutEntry = Descendants<Button>(config).Single(button => Equals(button.Content, AppBrand.ProductName));
            string? aboutTitle = null;
            bool aboutContentVerified = false;
            _ = config.Dispatcher.BeginInvoke(() =>
            {
                var about = System.Windows.Application.Current.Windows.OfType<AboutWindow>().SingleOrDefault();
                if (about is null) return;
                aboutTitle = about.Title;
                about.UpdateLayout();
                var blocks = Descendants<TextBlock>(about).ToArray();
                var text = blocks.Select(block => block.Text).ToArray();
                var link = blocks.SelectMany(block => block.Inlines.OfType<System.Windows.Documents.Hyperlink>()).SingleOrDefault();
                aboutContentVerified = Equals(about.Owner, config) && !config.IsActive &&
                    about.Icon is not null && text.Contains($"Version {AppBrand.Version}") &&
                    text.Contains(AppBrand.Copyright) && link?.NavigateUri == AppBrand.GitHubUri;
                about.Close();
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            aboutEntry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(aboutTitle == AppBrand.ProductName + "について" && aboutContentVerified, $"About dialog metadata or modal behavior is incorrect (title: {aboutTitle}, content: {aboutContentVerified})");
            ((Expander)config.FindName("ApiExpander")).IsExpanded = true;
            await Task.Delay(100); config.UpdateLayout();
            Check(config.ResizeMode == ResizeMode.CanResize && config.ActualHeight <= SystemParameters.WorkArea.Height, "Settings cannot resize or exceeds screen");
            config.Width = 720; config.Height = 500; config.UpdateLayout();
            Check(Math.Abs(config.ActualWidth - 720) < 2 && Math.Abs(config.ActualHeight - 500) < 2, "Settings resize is not applied");
            Check(!Descendants<TextBlock>(config).Any(text => text.Text.Contains("必須") ||
                text.Text.Contains("キーが不要") || text.Text.Contains("デフォルトは")), "Removed API explanatory copy remains");
            ((TabControl)config.FindName("SettingsTabs")).SelectedIndex = 1;
            config.UpdateLayout();
            Check(!Descendants<TextBlock>(config).Any(text => text.Text.Contains("生成中に馬の") || text.Text.Contains("Windowsのアニメーション")),
                "Removed animation explanations remain");
            ((TabControl)config.FindName("SettingsTabs")).SelectedIndex = 0;
            config.UpdateLayout();
            var test = Descendants<Button>(config).Single(button => Equals(button.Content, "接続テスト"));
            var close = Descendants<Button>(config).Single(button => Equals(button.Content, "閉じる"));
            Check(Math.Abs(test.TranslatePoint(new Point(), config).Y - close.TranslatePoint(new Point(), config).Y) < 2, "Footer actions are on separate rows");
            Check(System.Windows.Media.Fonts.GetFontFamilies(new Uri("pack://application:,,,/OjtAssistant.Desktop;component/Assets/Fonts/")).Any(), "Embedded pixel font unavailable");
            config.Close(); main.Close();
            Console.WriteLine("PASS: status read-only, checklist removed, latest week selected, settings capped, fixed one-row footer, embedded font");

            await CheckTemplateReviewAsync(root, settings, prefs);
            var workflow = new Workflow();
            var storageOptions = new MemoryStorageOptions { RootDirectory = root };
            var checkpoints = new JsonWorkflowCheckpointStore(Path.Combine(root, "workflow"));
            var documentWorkflow = new WeeklyDocumentWorkflow(workflow, new ClosedXmlSpreadsheetReader(),
                new JsonTemplateAnalysisCache(storageOptions), new WorkflowRecoveryService(checkpoints), checkpoints);
            var generationVm = new DocumentCreationViewModel(documentWorkflow,
                new JsonMemoryStore(storageOptions), prefs, settings, sample, "OJT_261130") {
                WorkContent = "既存処理を調査し、調査結果を資料にまとめて中間報告した。"
            };
            var page = new DocumentCreationWindow(generationVm) { Height = 700, ShowInTaskbar = false };
            page.Show(); page.UpdateLayout();
            var generation = generationVm.GenerateCommand.ExecuteAsync(null);
            await workflow.Started.Task;
            generationVm.CancelGenerationCommand.Execute(null);
            Check(generationVm.Activity.State == GenerationState.Cancelling && generationVm.IsBusy && !generation.IsCompleted,
                "Cancellation closed UI before the underlying request actually stopped");
            await generation;
            Check(workflow.Stopped && generationVm.Activity.State == GenerationState.Cancelled && !generationVm.IsBusy,
                "Cancellation did not reach underlying request");
            workflow.Wait = false;
            var windows = System.Windows.Application.Current.Windows.Count;
            typeof(DocumentCreationWindow).GetMethod("OnGenerate", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(page, [page, new RoutedEventArgs()]);
            await Until(() => !generationVm.IsBusy);
            await Task.Delay(100);
            Check(System.Windows.Application.Current.Windows.Count == windows && generationVm.GeneratedFields.Count > 0,
                "Fast generation opened a modal or lost results");
            var extra = (Expander)page.FindName("AdditionalExpander");
            extra.IsExpanded = true;
            generationVm.WorkContent = string.Join('\n', Enumerable.Repeat("既存処理を調査した。", 12));
            generationVm.AdditionalInstructions = string.Join('\n', Enumerable.Repeat("簡潔にまとめる", 12));
            page.UpdateLayout();
            Check(((DataGrid)page.FindName("ResultsTable")).ActualHeight >= 198, "Expanded inputs squeezed results below 200px");
            var export = Descendants<Button>(page).Single(button => Equals(button.Content, "Excelに出力"));
            Check(export.TranslatePoint(new Point(0, export.ActualHeight), page).Y < page.ActualHeight - 8, "Export footer clipped");
            page.Close();
            Console.WriteLine("PASS: cancellation waits for actual request shutdown, fast generation avoids modal, table and footer fit at 700 DIP");
        }
        finally { Directory.Delete(root, true); }
    }
    private static async Task CheckTemplateReviewAsync(string root, AiSettings settings, UiPreferences preferences)
    {
        var options = new MemoryStorageOptions { RootDirectory = root };
        var analyzer = new FixtureAnalyzer();
        var cache = new CachedTemplateAnalysisService(new JsonTemplateAnalysisCache(options), () => analyzer);
        var service = new TemplateLearningService(cache, new JsonTemplateRegistry(options));
        var registrations = new ServiceCollection();
        typeof(MainWindowViewModel).Assembly.GetType("OjtAssistant.Desktop.Configuration.ServiceRegistration")!
            .GetMethod("AddApplicationServices")!.Invoke(null, [registrations]);
        registrations.AddSingleton(options).AddSingleton(service).AddSingleton(settings).AddSingleton(preferences);
        registrations.AddSingleton<IWorkflowCheckpointStore>(new JsonWorkflowCheckpointStore(Path.Combine(root, "checkpoints")));
        using var services = registrations.BuildServiceProvider();
        var weekly = new WeeklyDocumentWorkflow(new Workflow { Wait = false }, new ClosedXmlSpreadsheetReader(),
            new JsonTemplateAnalysisCache(options), services.GetRequiredService<WorkflowRecoveryService>(),
            services.GetRequiredService<IWorkflowCheckpointStore>());
        var sample = Path.Combine(Directory.GetCurrentDirectory(), "OjtAssistant.Tests/TestData/OjtSample.xlsx");
        var twoWeeks = Path.Combine(root, "two-weeks.xlsx");
        using (var book = new ClosedXML.Excel.XLWorkbook(sample))
        {
            book.Worksheet("OJT_261130").CopyTo("OJT_261207");
            book.SaveAs(twoWeeks);
        }
        var weeks = new[] { "OJT_261130", "OJT_261207" }.Select(name => new DocumentCreationViewModel(
            weekly, new JsonMemoryStore(options), preferences, settings, twoWeeks, name) { WorkContent = name }).ToArray();
        var batch = new DocumentCreationWindow(weeks, services.GetRequiredService<WorkbookPublisher>()) { ShowInTaskbar = false };
        batch.Show();
        await weeks[0].GenerateCommand.ExecuteAsync(null);
        weeks[0].GeneratedFields.First().Value = "手動修正";
        ((Button)batch.FindName("GenerateRemaining")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => weeks[1].GeneratedFields.Count > 0 && !weeks[1].IsBusy);
        Check(weeks[0].GeneratedFields.First().Value == "手動修正" && batch.DataContext == weeks[1],
            "Batch generation lost edits or selected the wrong week");
        await CheckWorkbookRecoveryAsync(weeks, services, preferences, settings, twoWeeks);
        weeks[1].WorkContent += "更新";
        Check(!weeks[1].ExportCommand.CanExecute(null), "Stale draft still exportable");
        batch.Close();
        Console.WriteLine("PASS: weekly batch preserves hand edits and invalidates changed memo");
        var vm = new MainWindowViewModel(new ClosedXmlSpreadsheetReader(), services, settings);
        var owner = new OjtAssistant.Desktop.MainWindow(vm, services.GetRequiredService<AiSettingsViewModel>(), preferences);
        System.Windows.Application.Current.MainWindow = owner;
        owner.Show();
        var load = typeof(MainWindowViewModel).GetMethod("LoadFileAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var (file, target, row, column, endRow, endColumn) in new[]
        {
            ("ojt.xlsx", "OJT_261207", 2, 4, 2, 4), ("daily.xlsx", "本日", 3, 2, 3, 2),
            ("goals.xlsx", "当期", 4, 2, 5, 3), ("test.xlsx", "今回", 5, 3, 5, 3),
            ("expense.xlsx", "申請", 3, 2, 3, 2)
        })
        {
            var path = Path.Combine(Directory.GetCurrentDirectory(), "docs/experiments/phase0/samples", file);
            var selectedName = target;
            if (file == "daily.xlsx")
            {
                var copy = Path.Combine(root, new string('a', 92) + ".xlsx");
                using var workbook = new ClosedXML.Excel.XLWorkbook(path);
                selectedName = new string('日', 31);
                workbook.Worksheet(target).Name = selectedName;
                workbook.Worksheet(selectedName).CopyTo("追加分");
                workbook.SaveAs(copy);
                path = copy;
            }
            var range = new CellRange(new(row, column), new(endRow, endColumn));
            analyzer.FieldRange = range;
            var analysisCount = analyzer.Calls;
            for (int visit = file == "goals.xlsx" ? -1 : 0; visit < 2; visit++)
            {
                await (Task)load.Invoke(vm, [path])!;
                vm.IsTemplateMode = true;
                vm.SelectedSheet = vm.Sheets.Single(sheet => sheet.Name == selectedName);
                await Until(() => !vm.IsMatching);
                if (visit == 0 && file is "daily.xlsx" or "test.xlsx")
                {
                    vm.References.First().Selected = true;
                    await Until(() => !vm.IsMatching);
                }
                if (visit == 1 && file == "daily.xlsx")
                    Check(vm.References.Any(choice => choice.Selected), "Saved reference selection was lost");
                if (file == "daily.xlsx")
                    vm.AdditionalSheets.Single(item => item.Name == "追加分").Selected = true;
                Check(vm.OpenDocumentCreationCommand.CanExecute(null), "Next disabled for " + file + " " + vm.GenerationMessage);
                int reviews = 0, pages = 0;
                var deadline = DateTime.UtcNow.AddSeconds(8);
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                var reviewed = new HashSet<Window>();
                timer.Tick += (_, _) =>
                {
                    foreach (var window in System.Windows.Application.Current.Windows.OfType<Window>().ToArray())
                    {
                        if (window == owner || !window.IsVisible) continue;
                        if (DateTime.UtcNow > deadline) { window.Close(); continue; }
                        if (window is TemplateReviewWindow review && reviewed.Add(review))
                        {
                            reviews++;
                            if (visit < 0) { review.Close(); continue; }
                            if (file == "test.xlsx")
                            {
                                var fields = (DataGrid)review.FindName("Fields");
                                review.UpdateLayout();
                                var row = (DataGridRow)fields.ItemContainerGenerator.ContainerFromIndex(0);
                                var opening = (ToolTipEventArgs)Activator.CreateInstance(typeof(ToolTipEventArgs),
                                    BindingFlags.Instance | BindingFlags.NonPublic, null, [true], null)!;
                                row.RaiseEvent(opening);
                                Check(row.ToolTip is string preview && preview.Contains("再試験が必要"),
                                    "Mapped example missing from local review");
                                ((TemplateReviewWindow.Row)row.Item).Name = "TC-02 所見";
                            }
                            Descendants<Button>(review).Single(button => button.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        if (window is DocumentCreationWindow page)
                        {
                            pages++;
                            if (file == "daily.xlsx" && visit == 1)
                            {
                                var work = (TextBox)page.FindName("WorkInput");
                                var targets = (ComboBox)page.FindName("TargetSelector");
                                Check(targets.Items.Count == 2 && targets.IsVisible, "Sheet switcher missing");
                                work.Text = "first";
                                targets.SelectedIndex = 1;
                                Check(work.Text.Length == 0, "Memo leaked to second sheet");
                                work.Text = "second";
                                targets.SelectedIndex = 0;
                                Check(work.Text == "first", "First memo lost");
                                targets.SelectedIndex = 1;
                                Check(work.Text == "second", "Second memo lost");
                                work.Focus();
                                Check(work.MoveFocus(new System.Windows.Input.TraversalRequest(
                                    System.Windows.Input.FocusNavigationDirection.Next)), "Keyboard cannot leave the memo");
                            }
                            page.Close();
                        }
                    }
                };
                timer.Start();
                try { await vm.OpenDocumentCreationCommand.ExecuteAsync(null); }
                finally { timer.Stop(); }
                int targetsCount = file == "daily.xlsx" ? 2 : 1;
                Check(!vm.IsBusy && reviews == (visit <= 0 ? targetsCount : 0) && pages == (visit < 0 ? 0 : 1) &&
                    analyzer.Calls == analysisCount + targetsCount,
                    $"Unexpected review/creation/analysis count for {file}: {reviews}/{pages}/{analyzer.Calls - analysisCount}. {vm.GenerationMessage}");
            }
            if (file == "test.xlsx")
            {
                var saved = vm.SelectedCandidate!.Candidate!.Registration;
                var confirmed = saved.Version.Definition.GetAllFields().Single();
                Check(confirmed.Name == "TC-02 所見" &&
                    saved.Bindings.Single().History.Single().Fields[confirmed.Id].Range == range,
                    "Corrected meaning or historical mapping lost after reopen");
                Console.WriteLine("PASS: local example, corrected field name and mapping reused without reanalysis");
            }
            if (file == "daily.xlsx")
            {
                var registered = vm.SelectedCandidate!.Candidate!.Registration.Version;
                var field = registered.Definition.GetAllFields().Single();
                var conditional = registered.PublishNext(registered.Definition, registered.StructureFingerprint,
                    new Dictionary<string, FieldCondition> { [field.Id] = new("travel", false, "yes") },
                    "reviewer", DateTimeOffset.UtcNow);
                var adapter = new TemplateCreationWorkflow(new(registered.Scope, registered.TemplateId, path, path,
                    selectedName, [], null), conditional, services.GetRequiredService<TemplateDocumentWorkflow>(),
                    services.GetRequiredService<OjtAssistant.Application.Services.Memory.TemplateExportMemoryLearner>());
                var creation = new DocumentCreationViewModel(adapter, services.GetRequiredService<IMemoryStore>(),
                    preferences, settings, path, selectedName) { WorkContent = "出張した。" };
                var question = creation.Questions.Single();
                Check(!creation.CanStartGeneration, "External condition answered without confirmation");
                question.Answer = question.Answers.Single(answer => answer.Value == "yes");
                Check(creation.CanStartGeneration, "Answer did not enable generation");
                vm.References.First(item => item.Selected).Selected = false;
                await Until(() => !vm.IsMatching);
                Check(vm.References.All(item => !item.Selected) && vm.SelectedCandidate is null, "Cleared references were restored");
            }
        }
        owner.Close();
        Console.WriteLine("PASS: five synthetic workbooks confirmed through WPF review and found again locally");
    }

    private sealed class FixtureAnalyzer : ITemplateAnalyzer
    {
        public CellRange FieldRange { get; set; } = new(new(1, 1), new(1, 1));
        public int Calls { get; private set; }
        public Task<TemplateDefinition> AnalyzeAsync(TemplateAnalysisRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new TemplateDefinition { Name = request.TargetSheetName, DocumentType = "test",
                TargetSheetName = request.TargetSheetName, ReferenceSheetNames = request.ReferenceSheetNames,
                Sections = [new TemplateSection { Name = "Section", Id = "section", Fields = [new TemplateField
                {
                    Name = "Item", Id = "field", Range = FieldRange, DataType = FieldDataType.Text,
                    Evidence = request.ReferenceSheetNames.Select(sheet => new TemplateEvidenceReference(
                        TemplateEvidenceKind.HistoricalLayout, sheet, FieldRange)).ToArray()
                }] }] });
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static async Task Until(Func<bool> ready)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (!ready()) { if (started.ElapsedMilliseconds > 5000) throw new TimeoutException(); await Task.Delay(20); }
    }
    private sealed class ControlledLearning : IDocumentCreationWorkflow
    {
        public readonly List<Guid> Calls = [];
        public readonly TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task LearnExportAsync(WorkflowCheckpoint checkpoint, IReadOnlyList<string> instructions, CancellationToken token = default)
        {
            Calls.Add(checkpoint.Draft.Id);
            Started.TrySetResult();
            try { await Release.Task.WaitAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Cancelled.TrySetResult();
                throw;
            }
        }
        public Task<WorkflowDraft?> GenerateAsync(MemoryScope scope, string path, string sheet, DateOnly date,
            IReadOnlyList<string> work, string instructions, MemoryProcessingMode mode, Action sync, Action generate,
            CancellationToken token) => throw new NotSupportedException();
        public Task<WorkflowCheckpoint> ExportAsync(WorkflowDraft draft, IReadOnlyList<ApprovedFieldValue> fields,
            string path, Action<string> published) => throw new NotSupportedException();
    }

    private static async Task CheckWorkbookRecoveryAsync(DocumentCreationViewModel[] weeks, IServiceProvider services,
        UiPreferences preferences, AiSettings settings, string source)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(DocumentCreationViewModel);
        var store = services.GetRequiredService<IWorkflowCheckpointStore>();
        var publisher = services.GetRequiredService<WorkbookPublisher>();
        var memory = services.GetRequiredService<IMemoryStore>();
        var workflow = new ControlledLearning();
        DocumentCreationViewModel[] NewPages() => weeks.Select(w => new DocumentCreationViewModel(
            workflow, memory, preferences, settings, source, w.TargetSheetName)).ToArray();
        var pages = NewPages();
        var window = new DocumentCreationWindow(pages, publisher) { ShowInTaskbar = false };
        window.Show();
        await Until(() => pages[0].LastMemorySave.Length > 0);
        var connection = (string)type.GetMethod("ConnectionHash", flags)!.Invoke(pages[0], null)!;
        var reviews = new List<SheetReview>();
        foreach (var week in weeks)
        {
            var draft = (WorkflowDraft)type.GetField("_draft", flags)!.GetValue(week)!;
            draft = draft with { SourceFileHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source))),
                WeeklyProcessingMode = MemoryProcessingMode.ExternalAi };
            await services.GetRequiredService<WorkflowRecoveryService>().SaveDraftAsync(draft);
            var field = week.GeneratedFields.First(f => f.Position == new CellPosition(18, 7));
            reviews.Add(new SheetReview(draft, [field.ToApprovedField()], connection));
        }
        var output = Path.ChangeExtension(source, "published.xlsx");
        pages[0].IsBusy = true;
        window.Close();
        Check(window.IsVisible, "Closing must be blocked while writing the workbook");
        var items = await publisher.PublishAsync(reviews, output, _ => { });
        var work = (Task)type.GetMethod("CompletePagesAsync", flags)!.Invoke(pages[0], [pages, items])!;
        await workflow.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Check(pages.All(p => p.OutputFilePath == output && type.GetField("_completedCheckpoint", flags)!.GetValue(p) != null),
            "All pages must finish before the first learning request");
        window.Close();
        Check(!window.IsVisible, "Closing must be allowed after publication");
        await workflow.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await work.WaitAsync(TimeSpan.FromSeconds(10));
        Check(workflow.Calls.Count == 1 && !pages.Any(p => p.CanRetryLearning) && File.Exists(output),
            "Closing must stop subsequent learning without reporting failure or losing the workbook");
        workflow.Release.SetResult();
        // Reopening only one member must learn both, without turning single-sheet export into batch export.
        workflow.Calls.Clear();
        var one = NewPages()[0];
        var single = new DocumentCreationWindow([one], publisher) { ShowInTaskbar = false };
        single.Show();
        await Until(() => one.LastMemorySave.Length > 0);
        Check(workflow.Calls.ToHashSet().SetEquals(items.Select(i => i.Draft.Id)) && workflow.Calls.Count == 2 &&
            type.GetField("pages", flags)!.GetValue(one) is null, "Single-sheet recovery omitted a member");
        single.Close();

        var waiting = new ControlledLearning();
        var subset = new[] { weeks[0].TargetSheetName, "OJT_261214" }.Select(name =>
            new DocumentCreationViewModel(waiting, memory, preferences, settings, source, name)).ToArray();
        var partial = new DocumentCreationWindow(subset, publisher) { ShowInTaskbar = false };
        partial.Show();
        await waiting.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        partial.Close();
        await waiting.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(waiting.Calls.Count == 1 && !(await store.LoadAsync(items[0].Draft.Scope, waiting.Calls[0]))!.LearningFailed,
            "Close should cancel learning without failure or further requests");
        workflow.Calls.Clear();
        var selected = new[] { weeks[0].TargetSheetName, "OJT_261214" }.Select(name =>
            new DocumentCreationViewModel(workflow, memory, preferences, settings, source, name)).ToArray();
        var subsetWindow = new DocumentCreationWindow(selected, publisher) { ShowInTaskbar = false };
        subsetWindow.Show();
        await Until(() => selected[0].LastMemorySave.Length > 0);
        Check(workflow.Calls.Count == 2 && workflow.Calls.ToHashSet().SetEquals(items.Select(i => i.Draft.Id)),
            "Partial selection omitted an authorized member");
        subsetWindow.Close();
        Console.WriteLine("PASS: single and partial selection recover hidden members, close cancels active learning");
        var failed = items[1];
        await store.SaveAsync(failed with { LearningFailed = true, Revision = failed.Revision + 1 }, failed.Revision);
        workflow.Calls.Clear();
        var restored = NewPages();
        var reopened = new DocumentCreationWindow(restored, publisher) { ShowInTaskbar = false };
        reopened.Show();
        await Until(() => restored[1].CanRetryLearning);
        Check(!restored[0].CanRetryLearning && workflow.Calls.SequenceEqual([items[0].Draft.Id]), "Wrong automatic retry");
        ((ComboBox)reopened.FindName("TargetSelector")).SelectedIndex = 1;
        reopened.UpdateLayout();
        var retry = Descendants<Button>(reopened).Single(b => b.Command == restored[1].RetryLearningCommand);
        Check(retry.IsVisible, "Retry is not visible");
        ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(retry)
            .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
        await Until(() => !restored[1].CanRetryLearning && !restored[1].IsBusy);
        Check(workflow.Calls.SequenceEqual([items[0].Draft.Id, failed.Draft.Id]), "Retry affected another page");
        reopened.Close();
        Console.WriteLine("PASS: all pages completed before learning, reopen and independent weekly retry");
    }

    private sealed class Workflow : IDocumentWorkflowService
    {
        public bool Wait = true;
        public bool Stopped;
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<WorkflowDraft> GenerateDraftAsync(string source, ContentGenerationRequest request, CancellationToken token)
        {
            Started.TrySetResult();
            if (Wait)
            {
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { await Task.Delay(200); Stopped = true; throw; }
            }
            return new WorkflowDraft {
                Scope = request.Scope, TemplateId = request.TemplateId, Template = request.Template!, SourceFilePath = source,
                SourceFileHash = "test", Generation = new ContentGenerationResult {
                    Scope = request.Scope, TemplateId = request.TemplateId, TargetDate = request.TargetDate,
                    Fields = request.Template!.GetAllFields().Select(field => new GeneratedFieldValue { FieldId = field.Id, Value = "test" }).ToArray()
                }
            };
        }
        public Task<SpreadsheetWriteResult> ExportAsync(WorkflowExportRequest request, CancellationToken token) => throw new NotSupportedException();
    }
#pragma warning disable OPENAI001
    private static async Task CheckUnauthorizedRetryAsync(AiSettings settings, IHttpClientFactory clients, Handler handler)
    {
        using var unauthorized = new UnauthorizedHandler();
        using var http = new HttpClient(unauthorized);
        var sdk = new OpenAI.Responses.ResponsesClient(new System.ClientModel.ApiKeyCredential("test"),
            new OpenAI.Responses.ResponsesClientOptions
            {
                Endpoint = new Uri("https://example.invalid/v1"),
                Transport = new System.ClientModel.Primitives.HttpClientPipelineTransport(http)
            });
        Func<ChatGptTokens, string, IAiProvider> create = (tokens, model) => new ChatGptProvider(tokens, model, sdk);
        var type = typeof(AiSettings).Assembly.GetType("OjtAssistant.Desktop.Configuration.RefreshingChatGptProvider")!;
        var provider = (IAiProvider)Activator.CreateInstance(type, new ChatGptSession(settings, clients), settings, create)!;
        var before = handler.Refreshes;
        try
        {
            await provider.GenerateAsync(new AiRequest { Messages = [new(AiRole.User, "test")] });
            throw new InvalidOperationException("Unexpected 401 success");
        }
        catch (System.ClientModel.ClientResultException error) when (error.Status == 401) { }
        Check(unauthorized.Calls == 2 && handler.Refreshes == before + 1 && settings.IsChatGptSignedIn,
            "401 must refresh once, retry once and preserve the session");
        Console.WriteLine("PASS: repeated 401 triggers exactly one refresh and one retry");
    }
#pragma warning restore OPENAI001

    private sealed class UnauthorizedHandler : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                { Content = new StringContent("""{"error":{"message":"unauthorized"}}""", Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Factory(Handler handler) : IHttpClientFactory
    { public HttpClient CreateClient(string name) => new(handler, disposeHandler: false); }
    private sealed class Handler : HttpMessageHandler
    {
        public int Refreshes;
        public int Revocations;
        public string? Error;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
                return Json("""{"revocation_endpoint":"https://auth.openai.com/oauth/revoke"}""");
            if (request.RequestUri!.AbsolutePath == "/oauth/revoke") { Revocations++; return Json(""); }
            Check(request.RequestUri.AbsolutePath == "/api/accounts/oauth/token", "Unexpected authorization/inference request");
            Interlocked.Increment(ref Refreshes);
            var form = await request.Content!.ReadAsStringAsync(token);
            Check(form.Contains("client_id=oaiapp_persisted") && form.Contains("grant_type=refresh_token"), "Refresh registered another client");
            await Task.Delay(60, token);
            return Error is null ? Json("""{"access_token":"test-renewed","refresh_token":"test-rotated","expires_in":3600,"token_type":"Bearer"}""")
                : Json($$"""{"error":"{{Error}}"}""", HttpStatusCode.BadRequest);
        }
        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status) {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }
}

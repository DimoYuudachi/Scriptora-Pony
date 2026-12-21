using System.Diagnostics;
using OjtAssistant.Tests.Workflow;

if (args is [var id, var point, var mode])
{
    await TemplateWorkflowTests.CrashWorker.RunCrashWorkerAsync(Guid.Parse(id), point, mode == "restart", () =>
    {
        Console.WriteLine("READY");
        Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
    });
    return;
}

foreach (var stage in new[] { "staged", "pending1", "pending2", "pending3", "moved", "completed1", "completed2", "completed3", "learned1" })
{
    var run = Guid.NewGuid().ToString("N");
    var root = Path.Combine(Path.GetTempPath(), "template-workflow", run);
    if (Directory.Exists(root)) throw new IOException("Unexpected test directory.");
    Process Start(string mode) => Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
    {
        ArgumentList = { run, stage, mode }, UseShellExecute = false, RedirectStandardOutput = true,
        CreateNoWindow = true
    })!;
    using var worker = Start("interrupt");
    try
    {
        if (await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2)) != "READY")
            throw new IOException("Worker failed before " + stage);
    }
    finally
    {
        if (!worker.HasExited) worker.Kill();
        await worker.WaitForExitAsync();
    }
    using var restart = Start("restart");
    await restart.WaitForExitAsync();
    if (restart.ExitCode != 0) throw new IOException("Restart failed at " + stage);
    Console.WriteLine($"PASS {stage} killed={worker.Id} restarted={restart.Id}");
    Directory.Delete(root, recursive: true);
}

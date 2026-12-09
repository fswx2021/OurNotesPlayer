namespace OurNotesPlayer.App;

internal static class Program
{
    private static readonly string StartupLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OurNotesPlayer-OpenSource",
        "startup.log");

    [STAThread]
    private static void Main()
    {
        try
        {
            TraceStartup("process entry");
            ApplicationConfiguration.Initialize();
            TraceStartup("WinForms initialized");
            var mainForm = new MainForm();
            TraceStartup("main form constructed");
            mainForm.HandleCreated += (_, _) => TraceStartup($"window handle created: {mainForm.Handle}");
            mainForm.Load += (_, _) => TraceStartup("main form loaded");
            mainForm.Shown += (_, _) => TraceStartup("main form shown");
            mainForm.Show();
            TraceStartup($"main form Show returned: {mainForm.Handle}");
            Application.Run(mainForm);
            TraceStartup("message loop exited");
        }
        catch (Exception exception)
        {
            TraceStartup("fatal startup error: " + exception);
            MessageBox.Show(
                $"助手启动失败：{exception.Message}\n\n详细信息已写入：{StartupLogPath}",
                "OurNotesPlayer",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static void TraceStartup(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StartupLogPath)!);
            File.AppendAllText(StartupLogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostics must never become another startup failure.
        }
    }
}

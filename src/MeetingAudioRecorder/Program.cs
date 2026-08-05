namespace MeetingAudioRecorder;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        var baseDirectory = AppContext.BaseDirectory;
        Application.ThreadException += (_, e) => MessageBox.Show($"Error inesperado: {e.Exception.Message}", "Meeting Audio Recorder");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => new AppLogger(baseDirectory).Error("Unhandled exception", (Exception)e.ExceptionObject);
        Application.Run(new MainForm(baseDirectory));
    }
}

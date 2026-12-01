using System.Windows;

namespace TypeOver;

static class Program
{
    [STAThread]
    static void Main()
    {
        MainWindow? window = null;

        // Last-resort failsafe: whatever goes wrong, never leave the cursor clipped
        // or a key or button held on the iPad.
        AppDomain.CurrentDomain.UnhandledException += (_, _) =>
        {
            NativeMethods.ReleaseCursorClip();
            window?.EmergencyStop(CaptureExitReason.UnhandledException, TimeSpan.FromMilliseconds(500));
        };

        try
        {
            var app = new Application();
            app.Dispatcher.UnhandledException += (_, e) =>
            {
                window?.EmergencyStop(CaptureExitReason.UnhandledException, TimeSpan.Zero);
                window?.ShowError(e.Exception);
                e.Handled = true;
            };
            window = new MainWindow();
            app.Run(window);
        }
        finally
        {
            NativeMethods.ReleaseCursorClip();
        }
    }
}

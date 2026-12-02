using Avalonia;
using System;

namespace FATXTools.Gui
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            App.StartupPath = args.Length > 0 ? args[0] : null;
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .WithInterFont()
                .LogToTrace();
    }
}

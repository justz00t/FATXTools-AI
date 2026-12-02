using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using System;

namespace FATXTools.Gui
{
    public class App : Application
    {
        /// <summary>Image or drive to open at start-up (first command line argument).</summary>
        public static string StartupPath { get; set; }

        public override void Initialize()
        {
            RequestedThemeVariant = ThemeVariant.Default;   // follow the OS light/dark setting
            Styles.Add(new FluentTheme());
            Styles.Add(new StyleInclude(new Uri("avares://fatxtools-gui/"))
            {
                Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml"),
            });
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var window = new MainWindow();
                desktop.MainWindow = window;
                if (!string.IsNullOrEmpty(StartupPath))
                    window.Opened += async (s, e) => await window.OpenPathAsync(StartupPath);
            }

            base.OnFrameworkInitializationCompleted();
        }
    }
}

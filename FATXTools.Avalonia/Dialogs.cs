using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FATX.Imaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace FATXTools.Gui
{
    internal static class Ui
    {
        public static Button Button(string text, EventHandler<Avalonia.Interactivity.RoutedEventArgs> click, bool isDefault = false)
        {
            var b = new Button { Content = text, IsDefault = isDefault, Margin = new Thickness(4, 0, 0, 0) };
            b.Click += click;
            return b;
        }

        public static StackPanel ButtonRow(params Control[] buttons)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            foreach (var b in buttons) row.Children.Add(b);
            return row;
        }
    }

    /// <summary>
    /// Simple message dialog.
    /// </summary>
    public class MessageDialog : Window
    {
        public MessageDialog(string title, string message)
        {
            Title = title;
            Width = 520;
            SizeToContent = SizeToContent.Height;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(Ui.ButtonRow(Ui.Button("OK", (s, e) => Close(), true)));
            Content = panel;
        }

        public static Task Show(Window owner, string title, string message)
            => new MessageDialog(title, message).ShowDialog(owner);
    }

    /// <summary>
    /// Lists the physical drives so one can be opened read-only.
    /// </summary>
    public class OpenDriveDialog : Window
    {
        private readonly ListBox list = new ListBox { Height = 220 };

        public OpenDriveDialog()
        {
            Title = "Open Drive";
            Width = 640;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var hint = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? "Reading drives needs FATXTools to run as Administrator."
                : "Reading drives needs root (sudo) or membership in the 'disk' group.";

            var panel = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
            panel.Children.Add(new TextBlock { Text = "Select the Xbox / Xbox 360 drive. It is opened read-only.", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(list);
            panel.Children.Add(new TextBlock { Text = hint, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(Ui.ButtonRow(
                Ui.Button("Refresh", (s, e) => Refresh()),
                Ui.Button("Cancel", (s, e) => Close(null)),
                Ui.Button("Open", (s, e) => Close((list.SelectedItem as DiskInfo)?.Path), true)));
            Content = panel;
            list.DoubleTapped += (s, e) => Close((list.SelectedItem as DiskInfo)?.Path);
            Refresh();
        }

        private void Refresh()
        {
            List<DiskInfo> disks;
            try
            {
                disks = PhysicalDiskSource.ListDisks();
            }
            catch (Exception e)
            {
                disks = new List<DiskInfo>();
                Console.WriteLine($"Listing drives failed: {e.Message}");
            }
            list.ItemsSource = disks;
        }
    }

    /// <summary>
    /// Shows how to connect Claude Desktop / Claude Code to the fatxtools MCP server.
    /// </summary>
    public class McpSetupDialog : Window
    {
        public McpSetupDialog()
        {
            Title = "Use FATXTools with Claude";
            Width = 720;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var exe = FindCli();
            var jsonExe = exe.Replace("\\", "\\\\");
            var config = "{\n  \"mcpServers\": {\n    \"fatxtools\": {\n      \"command\": \"" + jsonExe + "\",\n      \"args\": [\"mcp\"]\n    }\n  }\n}";
            var claudeCode = $"claude mcp add fatxtools -- \"{exe}\" mcp";

            var panel = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "Claude can drive the recovery for you: open an image, find deleted game builds, verify executables and recover them. " +
                       "It uses your Claude subscription through the Model Context Protocol, no API key needed. The tools run on this computer and only read the image.",
            });
            panel.Children.Add(new TextBlock { Text = "Claude Desktop: Settings → Developer → Edit Config, add:", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            panel.Children.Add(Code(config));
            panel.Children.Add(new TextBlock { Text = "Claude Code:", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            panel.Children.Add(Code(claudeCode));
            if (!File.Exists(exe))
                panel.Children.Add(new TextBlock { Text = $"Note: the fatxtools command line tool was not found next to this program; adjust the path ({exe}).", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.OrangeRed });
            panel.Children.Add(new TextBlock { Text = "Then restart Claude and ask, for example: \"Open /path/to/xbox.img and find deleted game builds.\"", TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
            panel.Children.Add(Ui.ButtonRow(
                Ui.Button("Copy Claude Desktop config", async (s, e) => await CopyAsync(config)),
                Ui.Button("Copy Claude Code command", async (s, e) => await CopyAsync(claudeCode)),
                Ui.Button("Close", (s, e) => Close(), true)));
            Content = panel;
        }

        private static Control Code(string text) => new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x20, 0x80, 0x80, 0x80)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Child = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,monospace") },
        };

        private async Task CopyAsync(string text)
        {
            var clipboard = GetTopLevel(this)?.Clipboard;
            if (clipboard != null)
                await clipboard.SetTextAsync(text);
        }

        /// <summary>
        /// The command line tool ships next to the GUI.
        /// </summary>
        public static string FindCli()
        {
            var dir = AppContext.BaseDirectory;
            var name = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "fatxtools.exe" : "fatxtools";
            return Path.Combine(dir, name);
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using FATX;
using FATX.FileSystem;
using FATX.Recovery;
using FATX.Testing;
using FATXTools.Gui;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(FATXTools.Avalonia.Tests.TestApp))]

namespace FATXTools.Avalonia.Tests
{
    public class TestApp
    {
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    public class MainWindowTests
    {
        private static RecoverySession CreateSession()
        {
            var b = new FatxImageBuilder(Platform.X360, 64L * 1024 * 1024) { Policy = AllocationPolicy.NextFree };
            var t = new DateTime(2011, 6, 1, 10, 0, 0);
            var devkit = b.AddDirectory(b.Root, "Devkit", t);
            var keep = b.AddDirectory(devkit, "build_0612", t);
            b.AddFile(keep, "default.xex", ExecutableBuilders.BuildXex("game.exe", 0x41560817, new[] { 0x8000, 0x6000 }), t);
            b.AddFile(keep, "default.pdb", new byte[90000], t);
            var gone = b.AddDirectory(devkit, "build_0530", t.AddDays(-12));
            b.AddFile(gone, "default.xex", ExecutableBuilders.BuildXex("game.exe", 0x41560817, new[] { 0x8000, 0x8000, 0x2000 }, seed: 9), t.AddDays(-12));
            b.AddFile(gone, "default.map", new byte[30000], t.AddDays(-12));
            b.Delete(gone);
            var saves = b.AddDirectory(b.Root, "Content", t);
            b.AddFile(saves, "profile.gpd", new byte[5000], t);

            var reader = new DriveReader(b.ToStream()) { ByteOrder = ByteOrder.Big };
            reader.AddPartition("Partition1", 0, 64L * 1024 * 1024);
            return new RecoverySession(reader, "devkit.img");
        }

        private static T Find<T>(Control root) where T : Control
            => root.GetLogicalDescendants().OfType<T>().First();

        private static void Screenshot(Window window, string name)
        {
            var dir = Environment.GetEnvironmentVariable("FATX_SCREENSHOT_DIR");
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"));
        }

        [AvaloniaFact]
        public async Task OpensImageFindsDeletedFilesAndCarves()
        {
            var window = new MainWindow();
            window.Show();
            window.SetSession(CreateSession(), "devkit.img");
            Assert.Equal("FATXTools - devkit.img", window.Title);
            Screenshot(window, "1-opened");

            await window.RunMetadataAnalysisAsync();

            var grid = window.GetLogicalDescendants().OfType<DataGrid>().First();
            var tree = Find<TreeView>(window);
            var root = ((System.Collections.Generic.IEnumerable<TreeViewItem>)tree.ItemsSource).Single();
            var devkit = ((System.Collections.Generic.IEnumerable<TreeViewItem>)root.ItemsSource).Single(i => (i.Tag as FATXTools.Database.DatabaseFile)?.FileName == "Devkit");
            var builds = ((System.Collections.Generic.IEnumerable<TreeViewItem>)devkit.ItemsSource).ToList();
            Assert.Equal(2, builds.Count);
            var deletedBuild = builds.Single(i => (i.Tag as FATXTools.Database.DatabaseFile).IsDeleted);

            // Browse into the deleted build.
            devkit.IsExpanded = true;
            tree.SelectedItem = deletedBuild;
            Dispatcher.UIThread.RunJobs();
            var rows = ((System.Collections.Generic.IEnumerable<FileRow>)grid.ItemsSource).ToList();
            Assert.Contains(rows, r => r.File.FileName == "default.xex" && r.File.IsDeleted);
            grid.SelectedItem = rows.First(r => r.File.FileName == "default.xex");
            Dispatcher.UIThread.RunJobs();
            Screenshot(window, "2-deleted-build");

            await window.RunCarverAsync();
            var carved = window.GetLogicalDescendants().OfType<DataGrid>().Skip(1).First();
            var carvedRows = ((System.Collections.Generic.IEnumerable<CarvedRow>)carved.ItemsSource).ToList();
            Assert.Contains(carvedRows, r => r.Type == "XEX2" && r.Verification == "Verified");
            Screenshot(window, "3-carved");
            window.Close();
        }

        [AvaloniaFact]
        public void McpDialogShowsConfiguration()
        {
            var owner = new MainWindow();
            owner.Show();
            var dialog = new McpSetupDialog();
            dialog.Show(owner);
            var texts = dialog.GetLogicalDescendants().OfType<SelectableTextBlock>().Select(t => t.Text).ToList();
            Assert.Contains(texts, t => t.Contains("\"mcpServers\"") && t.Contains("fatxtools"));
            Assert.Contains(texts, t => t.StartsWith("claude mcp add fatxtools"));
            Screenshot(dialog, "4-mcp-setup");
            dialog.Close();
            owner.Close();
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FATX.Analyzers;
using FATX.Analyzers.Signatures;
using FATX.Formats;
using FATX.Recovery;
using FATXTools.Database;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FATXTools.Gui
{
    /// <summary>
    /// Cross-platform main window: open an image or drive, browse active and
    /// deleted files, run the analyzers and recover files.
    /// </summary>
    public class MainWindow : Window
    {
        private RecoverySession session;
        private PartitionState partition;
        private CancellationTokenSource cts;

        // Toolbar
        private readonly ComboBox partitionBox = new ComboBox { MinWidth = 220, Margin = new Thickness(0, 0, 8, 0) };
        private readonly ComboBox strategyBox = new ComboBox { ItemsSource = new[] { "Smart chains", "Contiguous chains" }, SelectedIndex = 0 };
        private readonly CheckBox freeOnlyBox = new CheckBox { Content = "Free space only", IsChecked = true };
        private readonly CheckBox verifyBox = new CheckBox { Content = "Verify executables", IsChecked = true };
        private readonly CheckBox deletedOnlyBox = new CheckBox { Content = "Deleted only" };
        private readonly TextBox filterBox = new TextBox { Watermark = "Filter by name (e.g. *.xex)", Width = 220 };
        private readonly List<Control> busyDisabled = new List<Control>();

        // Files tab
        private readonly TreeView folderTree = new TreeView();
        private readonly DataGrid fileGrid = new DataGrid();
        private readonly SelectableTextBlock details = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) };
        private DatabaseFile currentFolder;
        private bool showingAllMatches;

        // Carved tab
        private readonly DataGrid carvedGrid = new DataGrid();

        // Log tab
        private readonly TextBox logBox = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,monospace") };
        private readonly StringBuilder pendingLog = new StringBuilder();

        // Status bar
        private readonly TextBlock statusText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Text = "Open a drive image (File → Open Image) or a drive (File → Open Drive)." };
        private readonly ProgressBar progressBar = new ProgressBar { Width = 220, IsVisible = false, Margin = new Thickness(8, 0) };
        private readonly Button cancelButton;

        private readonly TabControl tabs = new TabControl();

        private static readonly IBrush[] RankBrushes =
        {
            null,
            new SolidColorBrush(Color.FromArgb(0x40, 0x30, 0xC0, 0x30)),
            new SolidColorBrush(Color.FromArgb(0x40, 0xA0, 0xC0, 0x20)),
            new SolidColorBrush(Color.FromArgb(0x40, 0xF0, 0x90, 0x20)),
            new SolidColorBrush(Color.FromArgb(0x40, 0xE0, 0x30, 0x30)),
        };

        public MainWindow()
        {
            Title = "FATXTools";
            Width = 1280;
            Height = 800;
            MinWidth = 800;
            MinHeight = 500;
            try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://fatxtools-gui/Assets/appicon.ico"))); } catch (Exception) { }

            cancelButton = new Button { Content = "Cancel", IsVisible = false };
            cancelButton.Click += (s, e) => cts?.Cancel();

            var root = new DockPanel();
            var menu = BuildMenu();
            DockPanel.SetDock(menu, Dock.Top);
            root.Children.Add(menu);

            var toolbar = BuildToolbar();
            DockPanel.SetDock(toolbar, Dock.Top);
            root.Children.Add(toolbar);

            var status = new Border
            {
                Padding = new Thickness(8, 4),
                BorderThickness = new Thickness(0, 1, 0, 0),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80)),
                Child = new DockPanel { Children = { WithDock(cancelButton, Dock.Right), WithDock(progressBar, Dock.Right), statusText } },
            };
            DockPanel.SetDock(status, Dock.Bottom);
            root.Children.Add(status);

            tabs.ItemsSource = new[]
            {
                new TabItem { Header = "Files", FontSize = 16, Content = BuildFilesTab() },
                new TabItem { Header = "Carved files", FontSize = 16, Content = BuildCarvedTab() },
                new TabItem { Header = "Log", FontSize = 16, Content = logBox },
            };
            root.Children.Add(tabs);
            Content = root;

            // Library code logs through Console; show it in the Log tab.
            Console.SetOut(new LogWriter(pendingLog));
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (s, e) => FlushLog();
            timer.Start();

            AddHandler(DragDrop.DropEvent, OnDrop);
            DragDrop.SetAllowDrop(this, true);
            UpdateEnabled();
        }

        private static Control WithDock(Control c, Dock dock)
        {
            DockPanel.SetDock(c, dock);
            return c;
        }

        // ------------------------------------------------------------------ UI

        private Menu BuildMenu()
        {
            MenuItem Item(string header, Func<Task> action, string gesture = null)
            {
                var item = new MenuItem { Header = header };
                if (gesture != null)
                    item.InputGesture = KeyGesture.Parse(gesture);
                item.Click += async (s, e) => await action();
                return item;
            }

            var close = Item("_Close", () => { CloseSession(); return Task.CompletedTask; });
            busyDisabled.Add(close);
            var openImage = Item("_Open Image...", OpenImageAsync, "Ctrl+O");
            var openDrive = Item("Open _Drive...", OpenDriveAsync);
            busyDisabled.Add(openImage);
            busyDisabled.Add(openDrive);

            KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Ctrl+O"), Command = new RelayCommand(async () => await OpenImageAsync()) });

            return new Menu
            {
                ItemsSource = new[]
                {
                    new MenuItem
                    {
                        Header = "_File",
                        ItemsSource = new object[] { openImage, openDrive, close, new Separator(), Item("E_xit", () => { Close(); return Task.CompletedTask; }) },
                    },
                    new MenuItem
                    {
                        Header = "_Claude",
                        ItemsSource = new object[] { Item("Use with Claude (MCP)...", () => new McpSetupDialog().ShowDialog(this)) },
                    },
                    new MenuItem
                    {
                        Header = "_Help",
                        ItemsSource = new object[]
                        {
                            Item("_About", () => MessageDialog.Show(this, "About FATXTools",
                                "FATXTools - data recovery for Xbox and Xbox 360 FATX drives.\n\n" +
                                "Recovers deleted files and folders, carves files by signature and verifies Xbox executables with their own checksums.\n\n" +
                                "Images and drives are only ever read.")),
                        },
                    },
                },
            };
        }

        private Control BuildToolbar()
        {
            partitionBox.SelectionChanged += (s, e) => SelectPartition(partitionBox.SelectedItem as PartitionState);
            partitionBox.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PartitionState>((p, _) =>
                new TextBlock { Text = p == null ? "" : p.Mounted ? $"{p.Name}  ({Format.Bytes(p.Volume.Length)})" : $"{p.Name}  (not mounted)" });

            strategyBox.SelectionChanged += async (s, e) => await ChangeStrategyAsync();
            ToolTip.SetTip(strategyBox, "How cluster chains of deleted files are predicted.\nSmart: skip clusters of files that existed before the deleted file was written.\nContiguous: assume consecutive clusters (original behavior).");

            var analyze = new Button { Content = "Find deleted files" };
            analyze.Click += async (s, e) => await RunMetadataAnalysisAsync();
            ToolTip.SetTip(analyze, "Scan every cluster for deleted directory entries and rebuild deleted folders.");

            var carve = new Button { Content = "Carve files" };
            carve.Click += async (s, e) => await RunCarverAsync();
            ToolTip.SetTip(carve, "Find files by their signatures (XEX, XBE, STFS, PDB, ...) when their directory entries are gone.");

            busyDisabled.AddRange(new Control[] { partitionBox, strategyBox, analyze, carve });

            var panel = new WrapPanel { Margin = new Thickness(8, 6), Orientation = Orientation.Horizontal };
            foreach (var c in new Control[] { new TextBlock { Text = "Partition:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }, partitionBox,
                     analyze, strategyBox, carve, freeOnlyBox, verifyBox })
            {
                c.Margin = new Thickness(0, 0, c == strategyBox || c == partitionBox ? 20 : 8, 0);
                c.VerticalAlignment = VerticalAlignment.Center;
                panel.Children.Add(c);
            }
            return panel;
        }

        private Control BuildFilesTab()
        {
            folderTree.SelectionChanged += (s, e) =>
            {
                if (folderTree.SelectedItem is TreeViewItem item)
                {
                    showingAllMatches = false;
                    ShowFolder(item.Tag as DatabaseFile);
                }
            };

            fileGrid.AutoGenerateColumns = false;
            fileGrid.IsReadOnly = true;
            fileGrid.CanUserSortColumns = true;
            fileGrid.SelectionMode = DataGridSelectionMode.Extended;
            fileGrid.GridLinesVisibility = DataGridGridLinesVisibility.None;
            fileGrid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(FileRow.Name)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
            fileGrid.Columns.Add(new DataGridTextColumn { Header = "Size", Binding = new Binding(nameof(FileRow.Size)), SortMemberPath = nameof(FileRow.SizeValue), Width = new DataGridLength(100) });
            fileGrid.Columns.Add(new DataGridTextColumn { Header = "Created", Binding = new Binding(nameof(FileRow.Created)), Width = new DataGridLength(180) });
            fileGrid.Columns.Add(new DataGridTextColumn { Header = "Modified", Binding = new Binding(nameof(FileRow.Modified)), Width = new DataGridLength(180) });
            fileGrid.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding(nameof(FileRow.Status)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            fileGrid.LoadingRow += (s, e) =>
            {
                if (e.Row.DataContext is FileRow row)
                    e.Row.Background = row.File.IsDeleted ? RankBrushes[Math.Min(4, Math.Max(1, row.Rank))] : null;
            };
            fileGrid.SelectionChanged += (s, e) => ShowDetails(fileGrid.SelectedItem as FileRow);
            fileGrid.DoubleTapped += (s, e) =>
            {
                if (fileGrid.SelectedItem is FileRow row && row.File.IsDirectory())
                    SelectFolderInTree(row.File);
            };

            filterBox.TextChanged += (s, e) => ApplyFilter();
            deletedOnlyBox.IsCheckedChanged += (s, e) => ApplyFilter();

            var identify = new Button { Content = "Identify / verify" };
            identify.Click += async (s, e) => await IdentifySelectedAsync();
            var repair = new Button { Content = "Repair chain" };
            repair.Click += async (s, e) => await RepairSelectedAsync();
            ToolTip.SetTip(repair, "For a deleted executable that fails verification: try other cluster layouts and keep the one whose checksums match.");
            busyDisabled.Add(identify);
            busyDisabled.Add(repair);

            var recoverSel = new Button { Content = "Recover selected..." };
            recoverSel.Click += async (s, e) => await RecoverSelectedAsync();
            var recoverDeleted = new Button { Content = "Recover all deleted..." };
            recoverDeleted.Click += async (s, e) => await RecoverAllDeletedAsync();
            busyDisabled.Add(recoverSel);
            busyDisabled.Add(recoverDeleted);

            var gridHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            gridHeader.Children.Add(WithDock(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { recoverSel, recoverDeleted } }, Dock.Right));
            gridHeader.Children.Add(WithDock(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { filterBox, deletedOnlyBox } }, Dock.Left));

            var detailsPanel = new DockPanel();
            detailsPanel.Children.Add(WithDock(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(8, 4), Children = { identify, repair } }, Dock.Top));
            detailsPanel.Children.Add(new ScrollViewer { Content = details });

            var right = new Grid { RowDefinitions = new RowDefinitions("Auto,*,4,180") };
            right.Children.Add(gridHeader);
            Grid.SetRow(fileGrid, 1);
            right.Children.Add(fileGrid);
            var hSplit = new GridSplitter { ResizeDirection = GridResizeDirection.Rows };
            Grid.SetRow(hSplit, 2);
            right.Children.Add(hSplit);
            var detailsBorder = new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80)),
                Child = detailsPanel,
            };
            Grid.SetRow(detailsBorder, 3);
            right.Children.Add(detailsBorder);

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,4,*"), Margin = new Thickness(8) };
            grid.Children.Add(folderTree);
            var split = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
            Grid.SetColumn(split, 1);
            grid.Children.Add(split);
            Grid.SetColumn(right, 2);
            right.Margin = new Thickness(6, 0, 0, 0);
            grid.Children.Add(right);
            return grid;
        }

        private Control BuildCarvedTab()
        {
            carvedGrid.AutoGenerateColumns = false;
            carvedGrid.IsReadOnly = true;
            carvedGrid.CanUserSortColumns = true;
            carvedGrid.SelectionMode = DataGridSelectionMode.Extended;
            void Col(string header, string path, double width, string sort = null, bool star = false)
                => carvedGrid.Columns.Add(new DataGridTextColumn
                {
                    Header = header,
                    Binding = new Binding(path),
                    SortMemberPath = sort ?? path,
                    Width = star ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(width),
                });
            Col("Image offset", nameof(CarvedRow.ImageOffset), 140, nameof(CarvedRow.ImageOffsetValue));
            Col("Name", nameof(CarvedRow.Name), 0, star: true);
            Col("Size", nameof(CarvedRow.Size), 110, nameof(CarvedRow.SizeValue));
            Col("Type", nameof(CarvedRow.Type), 110);
            Col("Title ID", nameof(CarvedRow.TitleId), 90);
            Col("Title", nameof(CarvedRow.Title), 0, star: true);
            Col("Verification", nameof(CarvedRow.Verification), 110);
            Col("Location", nameof(CarvedRow.Location), 100);

            var recover = new Button { Content = "Recover selected carved files..." };
            recover.Click += async (s, e) => await RecoverCarvedAsync(carvedGrid.SelectedItems.OfType<CarvedRow>().ToList());
            var recoverAll = new Button { Content = "Recover all carved files..." };
            recoverAll.Click += async (s, e) => await RecoverCarvedAsync((carvedGrid.ItemsSource as IEnumerable<CarvedRow>)?.ToList());
            busyDisabled.Add(recover);
            busyDisabled.Add(recoverAll);

            var panel = new DockPanel { Margin = new Thickness(8) };
            panel.Children.Add(WithDock(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 6), Children = { recover, recoverAll } }, Dock.Top));
            panel.Children.Add(carvedGrid);
            return panel;
        }

        // ------------------------------------------------------------- opening

        private async Task OpenImageAsync()
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open Xbox drive image",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Drive images") { Patterns = new[] { "*.img", "*.bin", "*.raw", "*.imgc", "*.dd" } },
                    FilePickerFileTypes.All,
                },
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (path != null)
                await OpenPathAsync(path);
        }

        private async Task OpenDriveAsync()
        {
            var path = await new OpenDriveDialog().ShowDialog<string>(this);
            if (!string.IsNullOrEmpty(path))
                await OpenPathAsync(path);
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            var path = e.Data.GetFiles()?.FirstOrDefault()?.TryGetLocalPath();
            if (path != null)
                _ = OpenPathAsync(path);
        }

        /// <summary>
        /// Opens an image file or a drive (\\.\PhysicalDriveN, /dev/sdX).
        /// </summary>
        public async Task OpenPathAsync(string path)
        {
            if (cts != null)
                return;

            RecoverySession opened = null;
            await RunBusyAsync($"Opening {Path.GetFileName(path)}...", (token, progress) =>
            {
                opened = new RecoverySession(path);
            });

            if (opened != null)
                SetSession(opened, path);
        }

        /// <summary>
        /// Shows an already opened session (used by tests and by OpenPathAsync).
        /// </summary>
        public void SetSession(RecoverySession newSession, string name)
        {
            CloseSession();
            session = newSession;
            Title = $"FATXTools - {Path.GetFileName(name)}";
            partitionBox.ItemsSource = session.Partitions;
            foreach (var p in session.Partitions.Where(p => !p.Mounted))
                Console.WriteLine($"{p.Name}: not mounted ({p.MountError})");

            // Pick the largest mounted partition (the data partition).
            var best = session.Partitions.Where(p => p.Mounted).OrderByDescending(p => p.Volume.Length).FirstOrDefault();
            partitionBox.SelectedItem = best;
            statusText.Text = best == null
                ? "No FATX partition could be mounted. See the Log tab."
                : $"Opened {name}: {session.Partitions.Count(p => p.Mounted)} partition(s). Use \"Find deleted files\" to scan for deleted data.";
            UpdateEnabled();
        }

        private void CloseSession()
        {
            partition = null;
            partitionBox.ItemsSource = null;
            folderTree.ItemsSource = null;
            fileGrid.ItemsSource = null;
            carvedGrid.ItemsSource = null;
            details.Text = "";
            session?.Dispose();
            session = null;
            Title = "FATXTools";
            UpdateEnabled();
        }

        private void SelectPartition(PartitionState p)
        {
            partition = p != null && p.Mounted ? p : null;
            RefreshTree();
            RefreshCarved();
            UpdateEnabled();
        }

        // --------------------------------------------------------- file views

        private void RefreshTree()
        {
            details.Text = "";
            if (partition == null)
            {
                folderTree.ItemsSource = null;
                fileGrid.ItemsSource = null;
                return;
            }

            var rootItem = new TreeViewItem { Header = $"{partition.Name} /", Tag = null, IsExpanded = true };
            AddFolders(rootItem, partition.Database.GetRootFiles(), 0);
            folderTree.ItemsSource = new[] { rootItem };
            folderTree.SelectedItem = rootItem;
            ShowFolder(null);
        }

        private void AddFolders(TreeViewItem parent, IEnumerable<DatabaseFile> files, int depth)
        {
            if (depth > 64)
                return;
            var items = new List<TreeViewItem>();
            foreach (var dir in files.Where(f => f.IsDirectory()).OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase))
            {
                var header = new TextBlock { Text = dir.FileName };
                if (dir.IsDeleted)
                {
                    header.Text += "  (deleted)";
                    header.Foreground = new SolidColorBrush(Color.FromRgb(0xD0, 0x40, 0x40));
                }
                var item = new TreeViewItem { Header = header, Tag = dir };
                AddFolders(item, dir.Children, depth + 1);
                items.Add(item);
            }
            parent.ItemsSource = items;
        }

        private void SelectFolderInTree(DatabaseFile folder)
        {
            TreeViewItem Find(IEnumerable<TreeViewItem> items)
            {
                foreach (var i in items ?? Enumerable.Empty<TreeViewItem>())
                {
                    if (i.Tag == folder) return i;
                    var found = Find(i.ItemsSource as IEnumerable<TreeViewItem>);
                    if (found != null)
                    {
                        i.IsExpanded = true;
                        return found;
                    }
                }
                return null;
            }

            var item = Find(folderTree.ItemsSource as IEnumerable<TreeViewItem>);
            if (item != null)
                folderTree.SelectedItem = item;
        }

        private void ShowFolder(DatabaseFile folder)
        {
            currentFolder = folder;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (partition == null)
            {
                fileGrid.ItemsSource = null;
                return;
            }

            var pattern = filterBox.Text?.Trim();
            bool deletedOnly = deletedOnlyBox.IsChecked == true;
            IEnumerable<DatabaseFile> files;

            if (!string.IsNullOrEmpty(pattern) || deletedOnly)
            {
                // A filter searches the whole partition.
                showingAllMatches = true;
                files = partition.Database.GetFiles().Values;
                if (deletedOnly) files = files.Where(f => f.IsDeleted);
                if (!string.IsNullOrEmpty(pattern))
                {
                    var regex = new System.Text.RegularExpressions.Regex(
                        "^" + System.Text.RegularExpressions.Regex.Escape(pattern.Contains('*') || pattern.Contains('?') ? pattern : "*" + pattern + "*")
                            .Replace("\\*", ".*").Replace("\\?", ".") + "$",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    files = files.Where(f => regex.IsMatch(f.FileName));
                }
                var rows = files.Select(f => new FileRow(f)).OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
                fileGrid.ItemsSource = rows;
                statusText.Text = $"{rows.Count} matching file(s) in {partition.Name}.";
                if (fileGrid.Columns[0].Header as string != "Path")
                {
                    fileGrid.Columns[0].Header = "Path";
                    ((DataGridTextColumn)fileGrid.Columns[0]).Binding = new Binding(nameof(FileRow.Path));
                }
                return;
            }

            if (fileGrid.Columns[0].Header as string != "Name")
            {
                fileGrid.Columns[0].Header = "Name";
                ((DataGridTextColumn)fileGrid.Columns[0]).Binding = new Binding(nameof(FileRow.Name));
            }

            var list = currentFolder == null ? partition.Database.GetRootFiles() : currentFolder.Children;
            fileGrid.ItemsSource = list
                .OrderByDescending(f => f.IsDirectory())
                .ThenBy(f => f.FileName, StringComparer.OrdinalIgnoreCase)
                .Select(f => new FileRow(f))
                .ToList();
        }

        private void ShowDetails(FileRow row, FormatInfo info = null)
        {
            if (row == null)
            {
                details.Text = "";
                return;
            }

            var f = row.File;
            var chain = f.ClusterChain ?? new List<uint>();
            int fragments = chain.Count == 0 ? 0 : 1 + Enumerable.Range(1, Math.Max(0, chain.Count - 1)).Count(i => chain[i] != chain[i - 1] + 1);
            var sb = new StringBuilder();
            sb.AppendLine(f.GetFullPath());
            sb.AppendLine($"{(f.IsDirectory() ? "Folder" : Format.Bytes(f.FileSize) + $" ({f.FileSize:N0} bytes)")}   ·   {FileRow.RankText(f.IsDeleted ? f.GetRanking() : 0)}");
            sb.AppendLine($"Created {row.Created}   Modified {row.Modified}   Accessed {f.LastAccessTime.AsDateTime():yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"First cluster {f.FirstCluster}   ·   {chain.Count} cluster(s) in {fragments} fragment(s)   ·   {f.GetCollisions()?.Count ?? 0} cluster(s) shared with other files" +
                          (f.HasCustomClusterChain ? "   ·   custom chain" : ""));
            sb.AppendLine($"Directory entry at image offset 0x{f.Offset:X}");
            if (info != null)
            {
                sb.AppendLine();
                sb.AppendLine($"Format: {info}");
                if (info.VerificationDetail != null) sb.AppendLine($"Verification: {info.Verification} - {info.VerificationDetail}");
                foreach (var w in info.Warnings) sb.AppendLine($"Warning: {w}");
                foreach (var kv in info.Properties) sb.AppendLine($"  {kv.Key}: {kv.Value}");
            }
            details.Text = sb.ToString();
        }

        private void RefreshCarved()
        {
            if (partition?.CarvedFiles == null)
            {
                carvedGrid.ItemsSource = null;
                return;
            }
            var baseOffset = partition.Volume.Offset + partition.Volume.FileAreaByteOffset;
            carvedGrid.ItemsSource = partition.CarvedFiles.Select((c, i) => new CarvedRow(i, c, baseOffset + c.Offset)).ToList();
        }

        // ------------------------------------------------------------ actions

        public async Task RunMetadataAnalysisAsync()
        {
            if (partition == null) return;
            var p = partition;
            var maximum = Math.Max(1, p.Volume.ClusterCount);
            await RunBusyAsync($"Scanning {p.Name} for deleted entries...", (token, progress) =>
            {
                session.RunMetadataAnalyzer(p, token, new Progress<int>(v => progress(v / (double)maximum)));
            });
            var deleted = p.Database.GetFiles().Values.Count(f => f.IsDeleted);
            RefreshTree();
            statusText.Text = $"{p.Name}: found {deleted:N0} deleted files and folders in {p.MetadataAnalysisTime.TotalSeconds:F1} s. Colored rows are deleted; green = intact, red = overwritten.";
        }

        private async Task ChangeStrategyAsync()
        {
            if (partition == null || session == null) return;
            var p = partition;
            var strategy = strategyBox.SelectedIndex == 1 ? ChainStrategy.Contiguous : ChainStrategy.SkipOlderAllocated;
            if (p.Database.ChainStrategy == strategy) return;
            await RunBusyAsync("Rebuilding cluster chains...", (token, progress) => session.SetChainStrategy(p, strategy));
            RefreshTree();
        }

        public async Task RunCarverAsync()
        {
            if (partition == null) return;
            var p = partition;
            bool freeOnly = freeOnlyBox.IsChecked == true, verify = verifyBox.IsChecked == true;
            var maximum = Math.Max(1.0, p.Volume.FileAreaLength / (double)FileCarverInterval.Cluster);
            await RunBusyAsync($"Carving {p.Name}...", (token, progress) =>
            {
                session.RunFileCarver(p, FileCarverInterval.Cluster, freeOnly, verify, token, new Progress<int>(v => progress(v / maximum)));
            });
            RefreshCarved();
            tabs.SelectedIndex = 1;
            statusText.Text = $"{p.Name}: carved {p.CarvedFiles?.Count ?? 0} file(s) in {p.CarveTime.TotalSeconds:F1} s.";
        }

        private async Task IdentifySelectedAsync()
        {
            if (!(fileGrid.SelectedItem is FileRow row) || row.File.IsDirectory() || partition == null) return;
            FormatInfo info = null;
            var p = partition;
            await RunBusyAsync($"Identifying {row.File.FileName}...", (token, progress) =>
            {
                info = FormatDetector.Identify(new ClusterChainSource(p.Volume, row.File.ClusterChain, row.File.FileSize), true, row.File.FileSize);
            });
            ShowDetails(row, info);
            if (info == null)
                details.Text += "\nFormat: not recognized.";
        }

        private async Task RepairSelectedAsync()
        {
            if (!(fileGrid.SelectedItem is FileRow row) || row.File.IsDirectory() || partition == null) return;
            if (!row.File.IsDeleted)
            {
                await MessageDialog.Show(this, "Repair chain", "Only deleted files need their cluster chain rebuilt.");
                return;
            }
            List<uint> chain = null;
            FormatInfo info = null;
            var p = partition;
            await RunBusyAsync($"Trying cluster layouts for {row.File.FileName}...", (token, progress) =>
            {
                chain = ChainRepair.TryRepair(p.Volume, row.File, out info);
            });
            if (chain == null)
            {
                await MessageDialog.Show(this, "Repair chain", "No cluster layout passes the file's checksums. The data is probably overwritten, or the file has no checksums to test.");
                return;
            }
            row.File.SetCustomClusterChain(chain);
            p.Integrity.Update();
            ShowDetails(row, info);
            statusText.Text = $"Repaired the cluster chain of {row.File.FileName}: it now verifies.";
        }

        private async Task<string> PickOutputFolderAsync()
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Recover files to...", AllowMultiple = false });
            return folders.FirstOrDefault()?.TryGetLocalPath();
        }

        private async Task RecoverSelectedAsync()
        {
            var files = fileGrid.SelectedItems.OfType<FileRow>().Select(r => r.File).ToList();
            if (files.Count == 0)
            {
                await MessageDialog.Show(this, "Recover", "Select files or folders in the list first.");
                return;
            }
            await RecoverAsync(files, keepPaths: showingAllMatches);
        }

        private async Task RecoverAllDeletedAsync()
        {
            if (partition == null) return;
            // Top-most deleted items: deleted files whose parent is not deleted
            // (deleted folders are recovered recursively).
            var files = partition.Database.GetFiles().Values
                .Where(f => f.IsDeleted && (f.GetParent() == null || !f.GetParent().IsDeleted))
                .ToList();
            if (files.Count == 0)
            {
                await MessageDialog.Show(this, "Recover", "No deleted files are known yet. Run \"Find deleted files\" first.");
                return;
            }
            await RecoverAsync(files, keepPaths: true);
        }

        private async Task RecoverAsync(List<DatabaseFile> files, bool keepPaths)
        {
            var target = await PickOutputFolderAsync();
            if (target == null) return;
            var p = partition;
            bool verify = verifyBox.IsChecked == true;
            FileRecoverer recoverer = null;
            int total = Math.Max(1, files.Count);
            await RunBusyAsync("Recovering files...", (token, progress) =>
            {
                recoverer = new FileRecoverer(p.Volume, token) { VerifyFormats = verify };
                int done = 0;
                foreach (var f in files)
                {
                    var dir = target;
                    if (keepPaths)
                    {
                        // Recreate the original folder structure.
                        var parts = f.GetFullPath().Split('/', StringSplitOptions.RemoveEmptyEntries);
                        dir = Path.Combine(new[] { target, p.Name }.Concat(parts.Take(parts.Length - 1).Select(FileRecoverer.SanitizeFileName)).ToArray());
                    }
                    recoverer.Save(f, dir);
                    progress(++done / (double)total);
                }
            });
            if (recoverer != null)
                await ShowRecoverySummary(recoverer, target);
        }

        private async Task RecoverCarvedAsync(List<CarvedRow> rows)
        {
            if (rows == null || rows.Count == 0 || partition == null) return;
            var target = await PickOutputFolderAsync();
            if (target == null) return;
            var p = partition;
            FileRecoverer recoverer = null;
            await RunBusyAsync("Saving carved files...", (token, progress) =>
            {
                recoverer = new FileRecoverer(p.Volume, token) { VerifyFormats = verifyBox.IsChecked == true };
                int done = 0;
                foreach (var r in rows)
                {
                    recoverer.Save(r.Signature, Path.Combine(target, p.Name + "_carved"));
                    progress(++done / (double)rows.Count);
                }
            });
            if (recoverer != null)
                await ShowRecoverySummary(recoverer, target);
        }

        private async Task ShowRecoverySummary(FileRecoverer recoverer, string target)
        {
            var files = recoverer.Results.Where(r => !r.IsDirectory).ToList();
            var sb = new StringBuilder();
            sb.AppendLine($"{files.Count} file(s), {Format.Bytes(files.Sum(r => r.BytesWritten))} written to {target}.");
            int verified = files.Count(r => r.Format?.Verification == VerificationStatus.Verified);
            int failed = files.Count(r => r.Format?.Verification == VerificationStatus.Failed);
            if (verified + failed > 0)
                sb.AppendLine($"Executables: {verified} verified intact, {failed} failed verification (corrupt or overwritten).");
            var errors = files.Where(r => r.Error != null).ToList();
            if (errors.Count > 0)
            {
                sb.AppendLine($"{errors.Count} error(s):");
                foreach (var e in errors.Take(10)) sb.AppendLine($"  {e.SourcePath}: {e.Error}");
            }
            foreach (var r in files.Where(r => r.Format?.Verification == VerificationStatus.Failed).Take(20))
                Console.WriteLine($"Verification failed: {r.SourcePath} ({r.Format.VerificationDetail})");
            statusText.Text = $"Recovered {files.Count} file(s) to {target}.";
            await MessageDialog.Show(this, "Recovery finished", sb.ToString());
        }

        // ------------------------------------------------------- busy / errors

        /// <summary>
        /// Runs work on a background thread with progress, cancellation and error reporting.
        /// </summary>
        private async Task RunBusyAsync(string message, Action<CancellationToken, Action<double>> work)
        {
            if (cts != null) return;
            cts = new CancellationTokenSource();
            statusText.Text = message;
            progressBar.IsVisible = true;
            progressBar.IsIndeterminate = true;
            cancelButton.IsVisible = true;
            UpdateEnabled();

            void Progress(double fraction) => Dispatcher.UIThread.Post(() =>
            {
                progressBar.IsIndeterminate = false;
                progressBar.Value = Math.Max(0, Math.Min(100, fraction * 100));
            });

            var token = cts.Token;
            try
            {
                await Task.Run(() => work(token, Progress), token);
            }
            catch (OperationCanceledException)
            {
                statusText.Text = "Cancelled.";
            }
            catch (Exception e)
            {
                Console.WriteLine($"Error: {e}");
                statusText.Text = "Error: " + e.Message;
                await MessageDialog.Show(this, "Error", e.Message);
            }
            finally
            {
                cts.Dispose();
                cts = null;
                progressBar.IsVisible = false;
                cancelButton.IsVisible = false;
                UpdateEnabled();
            }
        }

        private void UpdateEnabled()
        {
            bool busy = cts != null;
            foreach (var c in busyDisabled)
                c.IsEnabled = !busy && (session != null || c is MenuItem mi && (string)mi.Header != "_Close");
        }

        private void FlushLog()
        {
            string text;
            lock (pendingLog)
            {
                if (pendingLog.Length == 0) return;
                text = pendingLog.ToString();
                pendingLog.Clear();
            }
            var current = logBox.Text ?? "";
            if (current.Length > 1_000_000)
                current = current.Substring(current.Length - 500_000);
            logBox.Text = current + text;
            logBox.CaretIndex = logBox.Text.Length;
        }

        private sealed class LogWriter : TextWriter
        {
            private readonly StringBuilder target;
            public LogWriter(StringBuilder target) { this.target = target; }
            public override Encoding Encoding => Encoding.UTF8;
            public override void Write(char value) { lock (target) target.Append(value); }
            public override void Write(string value) { lock (target) target.Append(value); }
            public override void WriteLine(string value) { lock (target) target.Append(value).Append('\n'); }
        }

        private sealed class RelayCommand : System.Windows.Input.ICommand
        {
            private readonly Action action;
            public RelayCommand(Action action) { this.action = action; }
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object parameter) => true;
            public void Execute(object parameter) => action();
        }

        protected override void OnClosed(EventArgs e)
        {
            cts?.Cancel();
            session?.Dispose();
            base.OnClosed(e);
        }
    }
}

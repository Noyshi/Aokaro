// Copyright (c) 2026 Noyshi

using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private readonly StackPanel libraryTools = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly Button addSource = new() { Content = "添加", FontFamily = Typeface };
    private readonly Button manageSources = new() { Content = "管理", FontFamily = Typeface };
    private readonly Button manageGames = new() { Content = "管理", FontFamily = Typeface, Visibility = Visibility.Collapsed };
    private readonly Button selectionRemove = new() { Content = "移除", FontFamily = Typeface, Visibility = Visibility.Collapsed };
    private readonly TextBlock selectionStatus = Label("", 12, muted: true);
    private readonly Button librarySortButton = new() { Content = "排序", FontFamily = Typeface };
    private readonly Button rescan = new() { MinWidth = 40, Height = 32, Padding = new Thickness(0) };
    private const string RefreshGlyph = "\uE72C";
    private readonly FontIcon refreshIcon = new() { Glyph = RefreshGlyph, FontSize = 14, Width = 16, Height = 16 };
    private readonly ComboBox scopePicker = new() { FontFamily = Typeface, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 230 };
    private string? selectedScope;
    private bool updatingScopes;
    private readonly StackPanel gallery = new() { Spacing = 16 };
    private readonly Canvas tiles = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox search = new() { PlaceholderText = "搜索", FontFamily = Typeface };
    private readonly ComboBox filter = new() { FontFamily = Typeface, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock libraryStatus = Label("", 12, muted: true);
    private readonly TextBlock noResults = Label("没有匹配的游戏", 15, muted: true);
    private readonly Grid emptyAdd = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressRing scanning = new() { IsActive = false, Width = 22, Height = 22, IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    private sealed record LibraryTile(Grid Root, Button Face, Grid Content, Grid Cover, TextBlock Title,
        TextBlock State, string? CoverPath, Border Selection, Border MetadataBadge);
    private readonly Dictionary<string, LibraryTile> libraryTiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly UISettings uiSettings = new();
    private IReadOnlyList<Game> visibleGames = [];
    private bool libraryViewportQueued;
    private bool focusReturningTile;
    private LibraryViewKind libraryView;
    private readonly DispatcherTimer searchDelay = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly DispatcherTimer libraryUpdateDelay = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private bool libraryCardsDirty = true;
    private readonly HashSet<string> selectedGames = new(StringComparer.OrdinalIgnoreCase);
    private bool libraryManageMode;
    private int libraryViewportAttempts;

    private void BuildLibrary()
    {
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addSource.Flyout = AddMenu();
        manageSources.Click += async (_, _) => await Execute(ManageSources);
        AutomationProperties.SetName(manageSources, "管理游戏库和单独添加的游戏");
        manageGames.Click += async (_, _) => await Execute(ToggleLibraryManage);
        AutomationProperties.SetName(manageGames, "管理最近在玩、收藏或已通关游戏");
        libraryTools.Children.Add(addSource);
        libraryTools.Children.Add(manageSources);
        libraryTools.Children.Add(manageGames);
        BuildLibraryViewMenus();
        libraryTools.Children.Add(librarySortButton);
        rescan.Content = refreshIcon;
        NameAction(rescan, "重新扫描");
        rescan.Click += async (_, _) => await Execute(() => RefreshLibrary(discover: true));
        libraryTools.Children.Add(rescan);
        selectionRemove.Click += async (_, _) => await Execute(RemoveSelectedGames);
        NameAction(selectionRemove, "移除所选游戏");
        selectionStatus.VerticalAlignment = VerticalAlignment.Center;
        selectionStatus.Visibility = Visibility.Collapsed;
        libraryTools.Children.Add(selectionRemove);
        libraryTools.Children.Add(selectionStatus);
        Grid.SetColumn(libraryTools, 2);
        header.Children.Add(libraryTools);
        Grid.SetColumn(scopePicker, 1);
        header.Children.Add(scopePicker);
        AutomationProperties.SetName(scopePicker, "切换游戏来源");
        scopePicker.SelectionChanged += (_, _) =>
        {
            if (updatingScopes || scopePicker.SelectedItem is not ComboBoxItem item) return;
            selectedScope = item.Tag as string;
            RefreshCards();
            ScrollTo(0);
        };
        UpdateScopes();

        var filters = new Grid { ColumnSpacing = 8 };
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AutomationProperties.SetName(search, "搜索游戏、引擎或路径");
        search.TextChanged += (_, _) =>
        {
            searchDelay.Stop();
            if (IsLibraryPage(currentPage)) searchDelay.Start();
            else libraryCardsDirty = true;
        };
        searchDelay.Tick += (_, _) =>
        {
            searchDelay.Stop();
            RefreshCards();
            if (IsLibraryPage(currentPage)) ScrollTo(0);
        };
        libraryUpdateDelay.Tick += (_, _) =>
        {
            libraryUpdateDelay.Stop();
            RefreshCards();
        };
        filters.Children.Add(search);
        foreach (var name in new[] { "全部游戏", "多存档位置", "待确认" })
            filter.Items.Add(new ComboBoxItem { Content = name, FontFamily = Typeface });
        filter.SelectedIndex = 0;
        AutomationProperties.SetName(filter, "筛选游戏");
        filter.SelectionChanged += (_, _) => RefreshCards();
        Grid.SetColumn(filter, 1);
        filters.Children.Add(filter);
        gallery.Children.Add(filters);
        gallery.Children.Add(tiles);
        gallery.Children.Add(noResults);
        gallery.Loaded += (_, _) =>
        {
            libraryViewportAttempts = 0;
            QueueLibraryViewport();
        };
        gallery.Unloaded += (_, _) =>
        {
            // Re-rendering the library removes and re-adds the same gallery. Do not
            // discard the tiles the new render just laid out; page changes still clear.
            if (!IsLibraryPage(currentPage)) ClearLibraryTiles();
        };
        gallery.SizeChanged += (_, args) =>
        {
            if (args.NewSize.Width != args.PreviousSize.Width) QueueLibraryViewport();
        };
        detailScroll.SizeChanged += (_, _) => QueueLibraryViewport();
        detailScroll.ViewChanged += (_, _) => QueueLibraryViewport();
        Grid.SetRow(libraryStatus, 3);
        layout.Children.Add(libraryStatus);

        var add = (Button)XamlReader.Load("""
            <Button xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    Width="80" Height="80" CornerRadius="40" Padding="0"
                    Style="{StaticResource AccentButtonStyle}" />
            """);
        var plus = new FontIcon { Glyph = "\uE710", FontSize = 29 };
        add.Content = plus;
        NameAction(add, "添加游戏或游戏库");
        add.Flyout = AddMenu();
        var halo = (Border)XamlReader.Load("""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    Width="98" Height="98" CornerRadius="49" BorderThickness="2"
                    BorderBrush="{ThemeResource AccentFillColorDefaultBrush}" IsHitTestVisible="False" />
            """);
        halo.Opacity = .16;
        emptyAdd.Children.Add(halo);
        emptyAdd.Children.Add(add);
        emptyAdd.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        emptyAdd.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var hint = Label("点击 ＋ 添加游戏或游戏库", 14, muted: true);
        hint.Margin = new Thickness(0, 8, 0, 0);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(hint, 1);
        emptyAdd.Children.Add(hint);
        add.HorizontalAlignment = HorizontalAlignment.Center;
        add.VerticalAlignment = VerticalAlignment.Center;
        void Emphasize()
        {
            if (!uiSettings.AnimationsEnabled) return;
            var visual = ElementCompositionPreview.GetElementVisual(halo);
            visual.CenterPoint = new Vector3(49, 49, 0);
            var ripple = visual.Compositor.CreateVector3KeyFrameAnimation();
            ripple.Duration = TimeSpan.FromMilliseconds(580);
            ripple.InsertKeyFrame(0, new Vector3(.84f, .84f, 1));
            ripple.InsertKeyFrame(.7f, new Vector3(1.08f, 1.08f, 1));
            ripple.InsertKeyFrame(1, Vector3.One);
            visual.StartAnimation("Scale", ripple);
            var glyph = ElementCompositionPreview.GetElementVisual(plus);
            glyph.CenterPoint = new Vector3((float)plus.ActualWidth / 2, (float)plus.ActualHeight / 2, 0);
            var turn = glyph.Compositor.CreateScalarKeyFrameAnimation();
            turn.Duration = TimeSpan.FromMilliseconds(350);
            turn.InsertKeyFrame(0, -90);
            turn.InsertKeyFrame(1, 0);
            glyph.StartAnimation("RotationAngleInDegrees", turn);
        }
        add.Loaded += (_, _) => Emphasize();
        add.PointerEntered += (_, _) => Emphasize();
        add.GotFocus += (_, _) => { if (add.FocusState == FocusState.Keyboard) Emphasize(); };
        Grid.SetRow(emptyAdd, 2);
        layout.Children.Add(emptyAdd);
        Grid.SetRow(scanning, 2);
        layout.Children.Add(scanning);
    }

    private MenuFlyout AddMenu()
    {
        var menu = new MenuFlyout();
        foreach (var (text, single) in new[] { ("添加游戏库", false), ("添加游戏文件夹", true) })
        {
            var item = new MenuFlyoutItem { Text = text, FontFamily = Typeface };
            item.Click += async (_, _) => await Execute(() => PickSources(single));
            menu.Items.Add(item);
        }
        var steam = new MenuFlyoutItem { Text = "导入 Steam 游戏", FontFamily = Typeface };
        steam.Click += async (_, _) => await Execute(PickSteamGames);
        menu.Items.Add(steam);
        return menu;
    }

    private void UpdateScopes()
    {
        updatingScopes = true;
        try
        {
            scopePicker.Items.Clear();
            void Add(string title, string? scope)
            {
                var item = new ComboBoxItem { Content = title, Tag = scope, FontFamily = Typeface };
                if (!string.IsNullOrEmpty(scope)) ToolTipService.SetToolTip(item, scope);
                scopePicker.Items.Add(item);
                if (string.Equals(selectedScope, scope, StringComparison.OrdinalIgnoreCase)) scopePicker.SelectedItem = item;
            }
            Add("所有来源", null);
            var roots = settings.Sources.Where(s => !s.Single).ToArray();
            foreach (var root in roots)
            {
                var name = Path.GetFileName(root.Path);
                if (name.Length == 0 || roots.Count(x => string.Equals(Path.GetFileName(x.Path), name, StringComparison.OrdinalIgnoreCase)) > 1)
                    name = root.Path;
                Add(name, root.Path);
            }
            if (settings.Sources.Any(s => s.Single)) Add("单独添加", "");
            if (scopePicker.SelectedIndex < 0) scopePicker.SelectedIndex = 0;
            selectedScope = (scopePicker.SelectedItem as ComboBoxItem)?.Tag as string;
        }
        finally { updatingScopes = false; }
    }

    private void RefreshCards()
    {
        libraryCardsDirty = true;
        if (!IsLibraryPage(currentPage)) return;
        libraryCardsDirty = false;
        var entries = (settings.Members ?? []).DistinctBy(item => item.Folder, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(item => item.Folder, StringComparer.OrdinalIgnoreCase);
        var matching = scan.Games.Where(MatchesLibraryView).Select(game =>
        {
            var data = GameDetails(game);
            return new LibraryCardOrder(game, data?.Title ?? LocalTitle(game), data?.Publisher ?? game.LocalCompany,
                entries.GetValueOrDefault(game.Folder), settings.PlayRecordFor(game.Folder), playSessions.ContainsKey(game.Folder));
        }).Where(item => item.InView(libraryView));
        var ordered = LibraryCardOrder.Sort(matching, SelectedLibrarySort);
        if (!visibleGames.SequenceEqual(ordered, ReferenceEqualityComparer.Instance))
        {
            visibleGames = ordered;
            ClearLibraryTiles();
        }
        QueueLibraryViewport();
        noResults.Text = libraryView switch
        {
            LibraryViewKind.Favorites => "没有符合条件的收藏游戏",
            LibraryViewKind.Recent => "没有符合条件的最近游玩游戏",
            LibraryViewKind.Completed => "没有符合条件的已通关游戏",
            _ => "没有匹配的游戏",
        };
        noResults.Visibility = visibleGames.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        libraryStatus.Text = $"{visibleGames.Count} 款游戏" +
            (scan.Unmatched > 0 ? $" · {scan.Unmatched} 个目录未匹配" : "") +
            (scan.Unreadable > 0 ? $" · {scan.Unreadable} 个目录无法读取" : "");
        ToolTipService.SetToolTip(libraryStatus, string.IsNullOrEmpty(selectedScope) ? null : selectedScope);
    }

    private bool MatchesLibraryView(Game game)
    {
        if (selectedScope is not null && !settings.Sources.Any(source => source.Covers(game.Folder) &&
            (source.Single ? selectedScope.Length == 0 : string.Equals(source.Path, selectedScope, StringComparison.OrdinalIgnoreCase))))
            return false;
        if (filter.SelectedIndex == 1 && game.Locations.Count < 2) return false;
        if (filter.SelectedIndex == 2 && game.Locations.Count > 0 && game.Locations.All(location => location.CanBackup))
            return false;
        var query = search.Text.Trim();
        return query.Length == 0 || new[]
            {
                DisplayTitle(game), game.Title, game.Engine, game.Folder,
                GameDetails(game)?.Publisher ?? game.LocalCompany,
            }
            .Concat(game.Locations.Select(location => location.Path))
            .Any(value => value is not null && value.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void UpdateLibraryTile(Game game)
    {
        if (!IsLibraryPage(currentPage))
        {
            libraryCardsDirty = true;
            return;
        }
        if (!libraryUpdateDelay.IsEnabled) libraryUpdateDelay.Start();
        libraryTiles.TryGetValue(game.Folder, out var tile);
        if (tile is null) return;
        var title = DisplayTitle(game);
        if (tile.Title.Text != title)
        {
            tile.Title.Text = title;
            AutomationProperties.SetName(tile.Face, title);
            ToolTipService.SetToolTip(tile.Face, title);
        }
        var state = SaveStateText(game);
        if (tile.State.Text != state) tile.State.Text = state;
        tile.MetadataBadge.Visibility = unmatchedMetadata.Contains(game.Folder) && GameDetails(game) is null
            ? Visibility.Visible : Visibility.Collapsed;
        var coverKey = GameDetails(game)?.CardCover;
        var coverPath = Metadata.ImagePath(game, coverKey);
        if (tile.CoverPath == coverPath) return;
        var cover = TaggedCover(game, coverKey, tile.Cover.Height, includeSteam: true);
        tile.Content.Children.Remove(tile.Cover);
        tile.Content.Children.Insert(0, cover);
        libraryTiles[game.Folder] = tile with { Cover = cover, CoverPath = coverPath };
    }

    private static string SaveStateText(Game game) => game.Locations.Count switch
    {
        0 => "位置待确认",
        > 1 => $"{game.Locations.Count} 个位置",
        _ => game.Locations[0].State switch
        {
            SaveState.Available => "已有存档",
            SaveState.Review => "待确认",
            SaveState.Unreadable => "无法读取",
            _ => "未见存档",
        },
    };

    private static Border SteamBadge()
    {
        var label = Label("Steam", 11, bold: true);
        label.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
        return new Border
        {
            Child = label, CornerRadius = new CornerRadius(12), Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(6), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(228, 23, 35, 51)),
        };
    }

    private Grid TaggedCover(Game game, string? key, double height, bool includeSteam)
    {
        var panel = new Grid { Height = height };
        var art = Artwork(game, key, height, fill: true);
        art.Height = double.NaN;
        if (includeSteam) art.CornerRadius = new CornerRadius(9, 9, 0, 0);
        panel.Children.Add(art);
        if (includeSteam && game.SteamAppId is not null)
        {
            var steam = SteamBadge();
            steam.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(steam);
        }
        return panel;
    }

    private void ClearLibraryTiles()
    {
        tiles.Children.Clear();
        libraryTiles.Clear();
    }

    private void QueueLibraryViewport()
    {
        if (!IsLibraryPage(currentPage)) { libraryViewportAttempts = 0; return; }
        if (libraryViewportQueued) return;
        libraryViewportQueued = DispatcherQueue.TryEnqueue(() =>
        {
            libraryViewportQueued = false;
            if (closing || !IsLibraryPage(currentPage)) { libraryViewportAttempts = 0; return; }
            if (!gallery.IsLoaded || gallery.ActualWidth <= 0)
            {
                if (libraryViewportAttempts++ < 8) QueueLibraryViewport();
                else libraryViewportAttempts = 0;
                return;
            }
            libraryViewportAttempts = 0;
            LayoutLibraryViewport();
        });
    }

    private void LayoutLibraryViewport()
    {
        const double gap = 10;
        var width = gallery.ActualWidth;
        if (width <= 0) return;
        // Keep the original 7-column default-window size. Once the window is
        // genuinely wide, switch to the larger 178px cards and fill the width.
        var target = width >= 1800 ? 188 : 155;
        int columns = Math.Clamp((int)((width + gap) / target), 1, 40);
        double cellWidth = (width - gap * (columns - 1)) / columns;
        double cardWidth = Math.Min(178, cellWidth);
        double coverHeight = Math.Round(cardWidth * 1.38);
        double stride = coverHeight + 88;
        int rows = (visibleGames.Count + columns - 1) / columns;
        tiles.Height = rows * stride;
        if (rows == 0) return;

        var offset = Math.Max(0, detailScroll.VerticalOffset -
            ((FrameworkElement)gallery.Children[0]).ActualHeight - gallery.Spacing);
        double viewportHeight = Math.Max(detailScroll.ViewportHeight, detailScroll.ActualHeight);
        int firstRow = Math.Clamp((int)(offset / stride) - 1, 0, rows - 1);
        int lastRow = Math.Clamp((int)((offset + viewportHeight) / stride) + 1, firstRow, rows - 1);
        int firstIndex = firstRow * columns;
        int lastIndex = Math.Min(visibleGames.Count, (lastRow + 1) * columns);
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = firstIndex; i < lastIndex; i++)
        {
            var game = visibleGames[i];
            wanted.Add(game.Folder);
            if (!libraryTiles.TryGetValue(game.Folder, out var tile))
            {
                tile = GameTile(game, coverHeight);
                libraryTiles.Add(game.Folder, tile);
                tiles.Children.Add(tile.Root);
            }
            tile.Root.Width = cardWidth;
            tile.Cover.Height = coverHeight;
            Canvas.SetLeft(tile.Root, i % columns * (cellWidth + gap) + (cellWidth - cardWidth) / 2);
            Canvas.SetTop(tile.Root, i / columns * stride);
        }
        foreach (var key in libraryTiles.Keys.Where(key => !wanted.Contains(key)).ToArray())
        {
            tiles.Children.Remove(libraryTiles[key].Root);
            libraryTiles.Remove(key);
        }
        if (focusReturningTile && selectedPath is not null && libraryTiles.TryGetValue(selectedPath, out var selected))
        {
            focusReturningTile = false;
            selected.Face.Focus(FocusState.Programmatic);
        }
    }

    private LibraryTile GameTile(Game game, double coverHeight)
    {
        var tile = new Grid { MaxWidth = 178, VerticalAlignment = VerticalAlignment.Top, Tag = game.Folder };
        var face = new Button { Style = (Style)Application.Current.Resources["GameTileStyle"] };
        var context = new MenuFlyout();
        AddGameMarks(context, game);
        var remove = new MenuFlyoutItem { Text = "移出游戏库", FontFamily = Typeface, Icon = new SymbolIcon(Symbol.Remove) };
        remove.Click += async (_, _) => await Execute(() => RemoveGame(game));
        context.Items.Add(remove);
        tile.ContextFlyout = context;
        var surface = new Grid();
        surface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        surface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        surface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
        var coverKey = GameDetails(game)?.CardCover;
        var cover = TaggedCover(game, coverKey, coverHeight, includeSteam: true);
        surface.Children.Add(cover);
        var missingMetadata = new Border
        {
            Child = Label("未匹配到元数据", 11, bold: true),
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(232, 132, 35, 30)),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(6, 0, 0, 6), IsHitTestVisible = false,
            Visibility = unmatchedMetadata.Contains(game.Folder) && GameDetails(game) is null
                ? Visibility.Visible : Visibility.Collapsed,
        };
        cover.Children.Add(missingMetadata);
        var title = Label(DisplayTitle(game), 15);
        title.Margin = new Thickness(10, 8, 10, 0);
        title.MaxLines = 1;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetRow(title, 1);
        surface.Children.Add(title);
        var state = Label(SaveStateText(game), 12, muted: true);
        state.Margin = new Thickness(10, 0, 73, 0);
        state.MaxLines = 1;
        state.TextTrimming = TextTrimming.CharacterEllipsis;
        state.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(state, 2);
        surface.Children.Add(state);
        face.Content = surface;
        AutomationProperties.SetName(face, DisplayTitle(game));
        ToolTipService.SetToolTip(face, DisplayTitle(game));
        var selection = new Border
        {
            BorderBrush = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 196, 43, 28)),
            BorderThickness = new Thickness(3),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(36, 196, 43, 28)),
            IsHitTestVisible = false,
            Visibility = selectedGames.Contains(game.Folder) ? Visibility.Visible : Visibility.Collapsed,
        };
        face.Click += (_, _) =>
        {
            if (busy) return;
            if (libraryManageMode) ToggleGameSelection(game, selection);
            else OpenGameDetails(game);
        };
        tile.Children.Add(face);

        var folder = SaveFolderButton(game, compact: true);
        var play = new Button { Content = SystemIcon(((char)Symbol.Play).ToString()), Padding = new Thickness(6),
            MinWidth = 32, Height = 32 };
        NameAction(play, "启动游戏 · " + game.Title);
        play.Click += async (_, _) => await Execute(() => LaunchGame(game));
        var shortcuts = Actions(folder, play);
        shortcuts.Margin = new Thickness(0, 0, 5, 5);
        shortcuts.HorizontalAlignment = HorizontalAlignment.Right;
        shortcuts.VerticalAlignment = VerticalAlignment.Bottom;
        shortcuts.Visibility = libraryManageMode ? Visibility.Collapsed : Visibility.Visible;
        tile.Children.Add(shortcuts);
        tile.Children.Add(selection);
        return new(tile, face, surface, cover, title, state, Metadata.ImagePath(game, coverKey), selection, missingMetadata);
    }

    private bool IsManagementPage => currentPage is Page.Recent or Page.Favorites or Page.Completed;

    private Task ToggleLibraryManage()
    {
        if (!IsManagementPage) return Task.CompletedTask;
        libraryManageMode = !libraryManageMode;
        selectedGames.Clear();
        manageGames.Content = libraryManageMode ? "完成" : "管理";
        selectionRemove.Visibility = libraryManageMode ? Visibility.Visible : Visibility.Collapsed;
        selectionStatus.Visibility = libraryManageMode ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelectionStatus();
        ClearLibraryTiles();
        QueueLibraryViewport();
        return Task.CompletedTask;
    }

    private void EndLibraryManage()
    {
        if (!libraryManageMode) return;
        libraryManageMode = false;
        selectedGames.Clear();
        manageGames.Content = "管理";
        selectionRemove.Visibility = Visibility.Collapsed;
        selectionStatus.Visibility = Visibility.Collapsed;
        ClearLibraryTiles();
    }

    private void ToggleGameSelection(Game game, Border selection)
    {
        if (selectedGames.Remove(game.Folder)) selection.Visibility = Visibility.Collapsed;
        else
        {
            selectedGames.Add(game.Folder);
            selection.Visibility = Visibility.Visible;
        }
        UpdateSelectionStatus();
    }

    private void UpdateSelectionStatus()
    {
        selectionStatus.Text = selectedGames.Count == 0 ? "点选要移除的游戏" : $"已选 {selectedGames.Count} 款";
        selectionRemove.IsEnabled = selectedGames.Count > 0;
    }

    private Task RemoveSelectedGames()
    {
        if (!IsManagementPage || selectedGames.Count == 0) return Task.CompletedTask;
        var folders = selectedGames.ToArray();
        var view = libraryView;
        settings = Settings.Update(latest =>
        {
            foreach (var folder in folders)
            {
                latest = view switch
                {
                    LibraryViewKind.Favorites => latest.SetGameMark(folder, LibraryViewKind.Favorites, false),
                    LibraryViewKind.Completed => latest.SetGameMark(folder, LibraryViewKind.Completed, false),
                    LibraryViewKind.Recent => latest.HideRecent(folder),
                    _ => latest,
                };
            }
            return latest;
        });
        var count = folders.Length;
        EndLibraryManage();
        RefreshCards();
        Notify(view switch
        {
            LibraryViewKind.Favorites => $"已取消收藏 {count} 款游戏。",
            LibraryViewKind.Completed => $"已取消通关标记 {count} 款游戏。",
            _ => $"已从最近在玩移除 {count} 款游戏。",
        }, InfoBarSeverity.Success);
        return Task.CompletedTask;
    }

    private Button SaveFolderButton(Game game, bool compact = false)
    {
        var folder = new Button { Content = compact ? SystemIcon(FolderOpenGlyph) : "打开存档",
            FontFamily = Typeface, IsEnabled = game.Locations.Any(location => location.CanOpen) };
        if (compact)
        {
            folder.Padding = new Thickness(6);
            folder.MinWidth = 32;
            folder.Height = 32;
            NameAction(folder, "打开存档文件夹 · " + game.Title);
        }
        if (game.Locations.Count == 1)
            folder.Click += async (_, _) => await Execute(() => Open(game.Locations[0].Path));
        else if (game.Locations.Count > 1)
        {
            var menu = new MenuFlyout();
            foreach (var location in game.Locations)
            {
                var entry = new MenuFlyoutItem { Text = location.Label + " · " + location.Path, FontFamily = Typeface, IsEnabled = location.CanOpen };
                entry.Click += async (_, _) => await Execute(() => Open(location.Path));
                menu.Items.Add(entry);
            }
            folder.Flyout = menu;
        }
        return folder;
    }

    private void ReturnFromGame()
    {
        currentPage = detailsOriginPage;
        detailsOriginPage = Page.Library;
        notice.IsOpen = false;
        Render();
        focusReturningTile = IsLibraryPage(currentPage);
        ScrollTo(IsLibraryPage(currentPage) ? libraryOffset : 0);
    }

    private void ScrollTo(double offset)
    {
        if (offset > 0) detailScroll.UpdateLayout();
        detailScroll.ChangeView(null, offset, null, disableAnimation: true);
    }

    private void AnimateIn(UIElement element)
    {
        if (!uiSettings.AnimationsEnabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, .25f);
        fade.InsertKeyFrame(1, 1);
        fade.Duration = TimeSpan.FromMilliseconds(180);
        visual.StartAnimation("Opacity", fade);
    }

    private static void NameAction(Button button, string label)
    {
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, new ToolTip { Content = label, FontFamily = Typeface });
    }

    private Task BeginRescanFeedback()
    {
        AutomationProperties.SetItemStatus(rescan, "正在扫描");
        if (!uiSettings.AnimationsEnabled)
        {
            refreshIcon.Glyph = ((char)Symbol.Clock).ToString();
            return Task.CompletedTask;
        }

        var visual = ElementCompositionPreview.GetElementVisual(refreshIcon);
        visual.CenterPoint = new Vector3((float)refreshIcon.Width / 2, (float)refreshIcon.Height / 2, 0);
        var spin = visual.Compositor.CreateScalarKeyFrameAnimation();
        spin.InsertKeyFrame(0, 0);
        spin.InsertKeyFrame(1, 360, visual.Compositor.CreateLinearEasingFunction());
        spin.IterationBehavior = AnimationIterationBehavior.Forever;
        spin.Duration = TimeSpan.FromMilliseconds(550);
        visual.StartAnimation("RotationAngleInDegrees", spin);
        // Keep even a cached scan visible for one turn.
        return Task.Delay(spin.Duration);
    }

    private void EndRescanFeedback()
    {
        var visual = ElementCompositionPreview.GetElementVisual(refreshIcon);
        visual.StopAnimation("RotationAngleInDegrees");
        visual.RotationAngleInDegrees = 0;
        refreshIcon.Glyph = RefreshGlyph;
        AutomationProperties.SetItemStatus(rescan, "");
    }
}
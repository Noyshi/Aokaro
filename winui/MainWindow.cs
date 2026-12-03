// Copyright (c) 2026 Noyshi

using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;

namespace Aokaro;

internal sealed partial class MainWindow : Window
{
    private readonly Grid layout = new();
    private readonly ContentControl interactionSurface = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly NavigationView navigation = new();
    private static FontFamily Typeface => (FontFamily)Application.Current.Resources["ContentControlThemeFontFamily"];
    private const string FolderOpenGlyph = "\uE838";
    private const string InfoGlyph = "\uE946";
    private readonly StackPanel detail = new() { Spacing = 14 };
    private readonly InfoBar notice = new() { IsOpen = false, IsClosable = true, FontFamily = Typeface };
    private readonly Grid header = new() { ColumnSpacing = 10 };
    private readonly TextBlock sectionHeading = Label("游戏库", 28);
    private readonly ScrollViewer detailScroll = new();
    private readonly Button back;
    private enum Page { Home, Library, Recent, Favorites, Completed, Game, History, Downloads, Settings, About }
    private Page currentPage;
    private bool busy;
    private string? selectedPath;
    private Page detailsOriginPage = Page.Library;
    private double libraryOffset;
    private Settings settings = Settings.Load();
    private ScanResult scan = new([], 0, 0);
    private IReadOnlyList<SnapshotEntry> snapshots = [];

    public MainWindow()
    {
        Title = "Aokaro";
        AppWindow.Resize(new SizeInt32(1240, 810));
        var icon = EmbeddedAssets.LoadAppIcon();
        if (icon != 0) AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(icon));
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        layout.RequestedTheme = ElementTheme.Default;

        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Padding = new Thickness(24, 18, 24, 16);
        layout.RowSpacing = 8;

        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        back = new Button { Content = new SymbolIcon(Symbol.Back) };
        NameAction(back, "返回游戏库");
        back.Click += (_, _) => ReturnFromGame();
        header.Children.Add(back);
        sectionHeading.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(sectionHeading, 1);
        header.Children.Add(sectionHeading);
        layout.Children.Add(header);
        Grid.SetRow(notice, 1);
        layout.Children.Add(notice);
        detailScroll.Content = detail;
        detailScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        detailScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        detailScroll.HorizontalScrollMode = ScrollMode.Disabled;
        detailScroll.Padding = new Thickness(0, 2, 4, 4);
        Grid.SetRow(detailScroll, 2);
        layout.Children.Add(detailScroll);
        BuildLibrary();
        layout.Loaded += async (_, _) =>
        {
            var credential = LoadTouchGalCredential();
            if (settings.Members is null && Directory.Exists(settings.Library))
            {
                await credential;
                await Execute(() => ReviewSources([GameSource.From(settings.Library, false)]));
            }
            else if (settings.Members is { Length: > 0 } members)
            {
                scan = new ScanResult(members.OrderBy(member => member.Folder, StringComparer.OrdinalIgnoreCase)
                    .Select(member => new Game(member.Title, member.Engine, member.Folder, [])).ToArray(), 0, 0);
                Render();
                await Execute(RefreshLibrary);
            }
            await credential;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = OptimizeOfflineArtwork());
        };
        var titleBar = new TitleBar
        {
            Title = "Aokaro", FontFamily = Typeface,
        };
        titleBar.Loaded += async (_, _) =>
            titleBar.IconSource = new ImageIconSource { ImageSource = await EmbeddedAssets.LogoAsync(16) };
        titleBar.Resources["TitleBarIconMargin"] = new Thickness(0, 0, 8, 0);
        var home = new NavigationViewItem { FontFamily = Typeface, Content = "首页", Tag = "home", Icon = new SymbolIcon(Symbol.Home) };
        var library = new NavigationViewItem { FontFamily = Typeface, Content = "游戏库", Tag = "library", Icon = new SymbolIcon(Symbol.Library) };
        var recent = new NavigationViewItem { FontFamily = Typeface, Content = "最近在玩", Tag = "recent", Icon = SystemIcon("\uE823") };
        var favorites = new NavigationViewItem { FontFamily = Typeface, Content = "收藏", Tag = "favorites", Icon = SystemIcon("\uE734") };
        var completed = new NavigationViewItem { FontFamily = Typeface, Content = "已通关", Tag = "completed", Icon = SystemIcon("\uE73E") };
        var backups = new NavigationViewItem { FontFamily = Typeface, Content = "备份记录", Tag = "history", Icon = new SymbolIcon(Symbol.Save) };
        var about = new NavigationViewItem { FontFamily = Typeface, Content = "关于", Tag = "about", Icon = SystemIcon(InfoGlyph) };
        var preferences = new NavigationViewItem { FontFamily = Typeface, Content = "设置", Tag = "settings", Icon = new SymbolIcon(Symbol.Setting) };
        navigation.PaneDisplayMode = NavigationViewPaneDisplayMode.Left;
        navigation.IsPaneOpen = false;
        navigation.CompactPaneLength = 48;
        navigation.OpenPaneLength = 193;
        navigation.IsSettingsVisible = false;
        navigation.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
        navigation.AlwaysShowHeader = false;
        // The workspace draws the outline in both expanded and collapsed layouts.
        navigation.Resources["NavigationViewContentGridBorderThickness"] = new Thickness(0);
        navigation.Resources["NavigationViewMinimalContentGridBorderThickness"] = new Thickness(0);
        navigation.Resources["NavigationViewContentBackground"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        navigation.MenuItems.Add(home);
        navigation.MenuItems.Add(library);
        navigation.MenuItems.Add(recent);
        navigation.MenuItems.Add(favorites);
        navigation.MenuItems.Add(completed);
        navigation.MenuItems.Add(backups);
        navigation.FooterMenuItems.Add(DownloadsItem());
        navigation.FooterMenuItems.Add(preferences);
        navigation.FooterMenuItems.Add(about);
        navigation.SelectedItem = home;
        navigation.ItemInvoked += async (_, args) =>
        {
            if (args.InvokedItemContainer is not NavigationViewItem item || busy) return;
            var page = (item.Tag as string) switch
            {
                "home" => Page.Home, "history" => Page.History, "settings" => Page.Settings, "downloads" => Page.Downloads,
                "recent" => Page.Recent, "favorites" => Page.Favorites, "completed" => Page.Completed,
                "about" => Page.About, _ => Page.Library,
            };
            if (page == currentPage) return;
            if (IsLibraryPage(currentPage)) libraryOffset = detailScroll.VerticalOffset;
            notice.IsOpen = false;
            currentPage = page;
            if (page == Page.History)
                await Execute(async () => snapshots = await Task.Run(() => Snapshots.Find(settings.BackupDirectory)));
            Render();
            ScrollTo(IsLibraryPage(page) ? libraryOffset : 0);
        };
        var workspace = (Border)XamlReader.Load("""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    Background="{ThemeResource LayerFillColorDefaultBrush}"
                    BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}"
                    BorderThickness="1" CornerRadius="12" Margin="0,4,8,8" />
            """);
        interactionSurface.Content = layout;
        interactionSurface.FontFamily = Typeface;
        workspace.Child = interactionSurface;
        navigation.Content = workspace;
        var shell = new Grid { RequestedTheme = ElementTheme.Default };
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        shell.Children.Add(titleBar);
        Grid.SetRow(navigation, 1);
        shell.Children.Add(navigation);
        Content = shell;
        SetTitleBar(titleBar);
        Closed += (_, _) => EndPlayTracking();
        Render();
    }

    private async Task<string?> PickFolder(string start)
    {
        var picker = new FolderPicker(AppWindow.Id);
        if (Directory.Exists(start)) picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private async Task Execute(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        interactionSurface.IsEnabled = false;
        var navItems = navigation.MenuItems.Concat(navigation.FooterMenuItems).OfType<NavigationViewItem>().ToArray();
        foreach (var item in navItems) item.IsEnabled = false;
        notice.IsOpen = false;
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Notify(error.Message, InfoBarSeverity.Error);
        }
        finally
        {
            busy = false;
            interactionSurface.IsEnabled = true;
            foreach (var item in navItems) item.IsEnabled = true;
        }
    }

    private static bool IsLibraryPage(Page page) =>
        page is Page.Library or Page.Recent or Page.Favorites or Page.Completed;

    private void Render()
    {
        homeRefresh = null;
        homePlaybackChanged = null;
        detail.Children.Clear();
        var game = currentPage == Page.Game ? scan.Games.FirstOrDefault(x =>
            string.Equals(x.Folder, selectedPath, StringComparison.OrdinalIgnoreCase)) : null;
        if (currentPage == Page.Game && game is null) currentPage = detailsOriginPage;
        if (IsLibraryPage(currentPage))
        {
            var view = currentPage switch
            {
                Page.Recent => LibraryViewKind.Recent,
                Page.Favorites => LibraryViewKind.Favorites,
                Page.Completed => LibraryViewKind.Completed,
                _ => LibraryViewKind.All,
            };
            if (view != libraryView)
            {
                EndLibraryManage();
                libraryView = view;
                libraryCardsDirty = true;
            }
        }
        else
        {
            EndLibraryManage();
        }
        var library = IsLibraryPage(currentPage);
        var management = currentPage is Page.Recent or Page.Favorites or Page.Completed;
        if (library) UpdateLibrarySortButton();
        if (library && libraryCardsDirty) RefreshCards();
        var empty = library && scan.Games.Count == 0;
        var canRescanEmpty = empty && settings.Sources.Length > 0;
        header.Visibility = empty && !canRescanEmpty ? Visibility.Collapsed : Visibility.Visible;
        sectionHeading.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        libraryTools.Visibility = library ? Visibility.Visible : Visibility.Collapsed;
        addSource.Visibility = currentPage == Page.Library && !empty ? Visibility.Visible : Visibility.Collapsed;
        scopePicker.Visibility = library && settings.Sources.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        manageSources.Visibility = currentPage == Page.Library && !empty && settings.Sources.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        manageGames.Visibility = management && !empty ? Visibility.Visible : Visibility.Collapsed;
        rescan.Visibility = currentPage == Page.Library ? Visibility.Visible : Visibility.Collapsed;
        selectionRemove.Visibility = management && !empty && libraryManageMode ? Visibility.Visible : Visibility.Collapsed;
        selectionStatus.Visibility = management && !empty && libraryManageMode ? Visibility.Visible : Visibility.Collapsed;
        if (management) UpdateSelectionStatus();
        emptyAdd.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        detailScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        libraryStatus.Visibility = library && !empty ? Visibility.Visible : Visibility.Collapsed;
        back.Visibility = game is null ? Visibility.Collapsed : Visibility.Visible;
        if (game is not null) NameAction(back, detailsOriginPage == Page.Home ? "返回首页" : "返回游戏库");
        Grid.SetColumn(sectionHeading, game is null ? 0 : 1);
        sectionHeading.Text = currentPage switch
        {
            Page.Home => "首页", Page.History => "备份记录", Page.Settings => "设置", Page.Downloads => "元数据下载",
            Page.Recent => "最近在玩", Page.Favorites => "收藏", Page.Completed => "已通关",
            Page.About => "关于", Page.Game => DisplayTitle(game!), _ => LibraryHeading,
        };
        if (empty) return;
        if (currentPage == Page.Home) RenderHome();
        else if (currentPage == Page.Downloads) RenderDownloads();
        else if (currentPage == Page.Settings) RenderMetadataSettings();
        else if (currentPage == Page.About) RenderAbout();
        else if (currentPage == Page.History) RenderHistory();
        else if (game is not null) RenderGame(game);
        else if (IsLibraryPage(currentPage))
        {
            detail.Children.Add(gallery);
            QueueLibraryViewport();
        }
        AnimateIn(detail);
    }

    private void RenderGame(Game game)
    {
        detail.Children.Add(GameHero(game));
        detail.Children.Add(GameFacts(game));
        RenderGameMetadata(game);
        detail.Children.Add(GameSaves(game));
    }

    private static Task Open(string path)
    {
        Settings.OpenFolder(path);
        return Task.CompletedTask;
    }

    private async Task LaunchGame(Game game)
    {
        if (playSessions.ContainsKey(game.Folder) || pendingSteamLaunches.Contains(game.Folder))
        {
            Notify("这款游戏正在游玩。", InfoBarSeverity.Informational);
            return;
        }
        var entry = Settings.Load().EntryFor(game.Folder);
        if (entry is null) throw new IOException("这款游戏已移出游戏库。");
        if (!ValidLauncher(entry.Launcher) && uint.TryParse(game.SteamAppId, out var steamId) && steamId > 0)
        {
            if (!Directory.Exists(game.Folder)) throw new IOException("Steam 游戏安装目录无法访问。");
            using var client = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"steam://rungameid/{steamId}")
            { UseShellExecute = true });
            if (entry.HiddenFromRecent)
                settings = Settings.Update(latest => latest.ShowRecent(game.Folder));
            _ = TrackSteamLaunch(game);
            return;
        }
        var path = entry.Launcher;
        bool remember = !ValidLauncher(path);
        if (remember)
        {
            path = await PickLauncher(game, "启动");
            if (path is null) return;
        }
        if (path is null || !ValidLauncher(path))
            throw new IOException("请选择有效的游戏启动程序（.exe）。");

        var launched = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = true,
        });
        try
        {
            settings = Settings.Update(latest =>
            {
                var next = remember ? latest.SetLauncher(game.Folder, path) : latest;
                if (entry.HiddenFromRecent) next = next.ShowRecent(game.Folder);
                return next.UpdatePlayRecord(game.Folder,
                    record => record with { Launches = record.Launches + 1, LastPlayed = DateTimeOffset.UtcNow });
            });
        }
        finally
        {
            if (launched is not null) _ = TrackPlay(game, launched);
            UpdateGameView(game);
        }
    }

    private void RenderAbout()
    {
        var assembly = typeof(MainWindow).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString();
        var logo = new Image
        {
            Width = 52,
            Height = 52,
            VerticalAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(logo, "Aokaro 图标");
        logo.Loaded += async (_, _) => logo.Source = await EmbeddedAssets.LogoAsync(52);
        detail.Children.Add(AboutCard(logo, Group(Label("Aokaro", 23, bold: true),
            Label($"版本 {version}", 13, muted: true), Label("定位与查看 Galgame 存档，支持备份和还原。", 14),
            AboutActionRow(Label("© 2026 Noyshi", 12, muted: true), Action("检查更新", CheckForUpdates, accent: true)))));

        var avatar = new PersonPicture
        {
            DisplayName = "Noyshi", Width = 56, Height = 56, VerticalAlignment = VerticalAlignment.Top,
            ProfilePicture = EmbeddedAssets.Image("Noyshi.jpg", decodeWidth: 192),
        };
        detail.Children.Add(AboutCard(avatar, Group(Label("作者", 13, muted: true),
            AboutActionRow(Label("Noyshi", 19, bold: true), Action("支持我", ShowSupport)))));

        detail.Children.Add(Card(Group(
            Label("反馈", 17, bold: true),
            FeedbackRow("报告错误", "\uEBE8", () => OpenFeedbackMail("报告错误")),
            FeedbackRow("建议功能", "\uEA80", () => OpenFeedbackMail("建议功能")),
            FeedbackRow("讨论区", "\uE8BD", ShowDiscussion, external: false),
            FeedbackRow("许可协议", "\uE8A5", ShowLicenses, external: false))));
    }

    private Button FeedbackRow(string name, string glyph, Func<Task> handler, bool external = true)
    {
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = SystemIcon(glyph);
        icon.FontSize = 20;
        row.Children.Add(icon);
        var text = Label(name, 14);
        text.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var arrow = SystemIcon(external ? "\uE8A7" : "\uE76C");
        Grid.SetColumn(arrow, 2);
        row.Children.Add(arrow);
        var button = Action(name, handler);
        button.Content = row;
        button.MinHeight = 54;
        button.Padding = new Thickness(14, 8, 14, 8);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static Task OpenFeedbackMail(string topic) =>
        OpenFeedbackLink("mailto:Noyshi@foxmail.com?subject=" + Uri.EscapeDataString($"Aokaro · {topic}"));

    private async Task ShowDiscussion()
    {
        var root = layout.XamlRoot;
        var image = new Image
        {
            Source = EmbeddedAssets.Image("Discussion-QQ.jpg"),
            Stretch = Stretch.Uniform, MaxHeight = 460, HorizontalAlignment = HorizontalAlignment.Center,
        };
        AutomationProperties.SetName(image, "Aokaro 意见反馈 QQ 群二维码，群号 1136048412");
        void FitImage() => image.Width = Math.Clamp(Math.Min(root.Size.Width - 96, (root.Size.Height - 152) * .78), 120, 360);
        void OnRootChanged(XamlRoot _, XamlRootChangedEventArgs __) => FitImage();
        var dialog = new ScrollableDialog
        {
            XamlRoot = root, FontFamily = Typeface, Title = "讨论区", Content = image,
            CloseButtonText = "关闭", DefaultButton = ContentDialogButton.Close,
        };
        FitImage();
        root.Changed += OnRootChanged;
        try { await dialog.ShowAsync(); }
        finally { root.Changed -= OnRootChanged; }
    }

    private static async Task OpenFeedbackLink(string url)
    {
        if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(url)))
            throw new IOException("无法打开链接。请检查 Windows 的默认应用设置。");
    }

    private async Task ShowLicenses()
    {
        (string Title, string File)[] entries =
        [
            ("Saira · Omnibus-Type · SIL OFL 1.1", "Saira-OFL.txt"),
            ("MiSans · 小米字体许可", "MiSans-License.pdf"),
            ("FluentSetup · Tianli · MIT", "FluentSetup-MIT.txt"),
            ("FluentSetup · 第三方声明（含 Visual C++ 运行库）", "FluentSetup-ThirdPartyNotices.md"),
            ("Zstandard · Meta Platforms · BSD 3-Clause", "Zstandard-BSD.txt"),
            ("C++/WinRT · Microsoft · MIT", "CppWinRT-MIT.txt"),
            (".NET 运行时 · 许可", "DotNet-LICENSE.txt"),
            (".NET 运行时 · 第三方声明", "DotNet-THIRD-PARTY-NOTICES.txt"),
            ("System.Numerics.Tensors · 许可", "System-Numerics-Tensors-LICENSE.txt"),
            ("System.Numerics.Tensors · 第三方声明", "System-Numerics-Tensors-THIRD-PARTY-NOTICES.txt"),
            ("Windows App SDK / WinUI 3 · Microsoft 软件许可", "WindowsAppSDK-LICENSE.txt"),
            ("Windows App SDK · 第三方声明", "WindowsAppSDK-NOTICE.txt"),
            ("WinUI 3 · 第三方声明", "WinUI-NOTICE.txt"),
            ("SkiaSharp · MIT", "SkiaSharp-LICENSE.txt"),
            ("SkiaSharp 原生图像组件 · 第三方声明", "SkiaSharp-THIRD-PARTY-NOTICES.txt"),
            ("WebView2 SDK · 许可", "WebView2-LICENSE.txt"),
            ("WebView2 SDK · 第三方声明", "WebView2-NOTICE.txt"),
            ("Windows ML · Microsoft 软件许可", "WindowsML-LICENSE.txt"),
            ("Windows ML / ONNX Runtime · 第三方声明", "WindowsML-ThirdPartyNotices.txt"),
        ];
        var selector = new ComboBox
        {
            FontFamily = Typeface, ItemsSource = entries.Select(entry => entry.Title).ToArray(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(selector, "第三方许可列表");
        var document = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        int loadGeneration = 0;
        selector.SelectionChanged += async (_, _) =>
        {
            if (selector.SelectedIndex < 0) return;
            int generation = ++loadGeneration;
            var (title, file) = entries[selector.SelectedIndex];
            using var source = EmbeddedAssets.Open("Notices", file);
            if (!file.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                using var reader = new StreamReader(source);
                var text = Label(reader.ReadToEnd(), 13);
                text.IsTextSelectionEnabled = true;
                document.Content = text;
                return;
            }

            var official = new HyperlinkButton
            {
                FontFamily = Typeface, Content = "打开小米官网许可原文",
                NavigateUri = new Uri("https://hyperos.mi.com/font-download/MiSans%E5%AD%97%E4%BD%93%E7%9F%A5%E8%AF%86%E4%BA%A7%E6%9D%83%E8%AE%B8%E5%8F%AF%E5%8D%8F%E8%AE%AE.pdf"),
            };
            var pages = Group(official);
            document.Content = pages;
            try
            {
                using var stream = source.AsRandomAccessStream();
                var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(stream);
                for (uint i = 0; i < pdf.PageCount && generation == loadGeneration; i++)
                {
                    using var page = pdf.GetPage(i);
                    using var rendered = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                    await page.RenderToStreamAsync(rendered, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = 1000 });
                    rendered.Seek(0);
                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(rendered);
                    var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
                    AutomationProperties.SetName(image, $"{title} · 第 {i + 1} 页");
                    if (generation == loadGeneration) pages.Children.Add(image);
                }
            }
            catch (Exception error) when (error is IOException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                if (generation == loadGeneration) pages.Children.Add(Label("无法显示内置 PDF，请通过上方链接查看原文。", 13, muted: true));
            }
        };
        selector.SelectedIndex = 0;
        var dialog = new ScrollableDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "许可协议",
            Content = Group(selector, document), CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Close,
        };
        try { await dialog.ShowAsync(); }
        finally { loadGeneration++; }
    }

    private async Task ShowSupport()
    {
        var wechat = new SelectorBarItem { Text = "微信支付", FontFamily = Typeface };
        var alipay = new SelectorBarItem { Text = "支付宝", FontFamily = Typeface };
        var methods = new SelectorBar { FontFamily = Typeface };
        methods.Items.Add(wechat);
        methods.Items.Add(alipay);
        var code = new Image { Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center };
        void SwitchCode()
        {
            bool useAlipay = methods.SelectedItem == alipay;
            string asset = useAlipay ? "Support-Alipay.jpg" : "Support-WeChat.png";
            code.Source = EmbeddedAssets.Image(asset);
            AutomationProperties.SetName(code, useAlipay ? "支付宝收款码" : "微信支付收款码");
        }
        methods.SelectedItem = wechat;
        SwitchCode();
        methods.SelectionChanged += (_, _) => SwitchCode();

        var body = Group(
            Label("Aokaro 的所有功能都可以免费使用。如果它对你有帮助，欢迎自愿赞助。你的支持是我继续维护和更新的动力。", 14),
            methods, code,
            Label("单次赞助满 10 元时，请在付款备注中填写你愿意公开的昵称，我会把它写进感谢名单。", 14));
        var root = layout.XamlRoot;
        void FitCode() => code.Width = code.Height = Math.Clamp(root.Size.Height - 272, 112, 280);
        void OnRootChanged(XamlRoot _, XamlRootChangedEventArgs __) => FitCode();
        var dialog = new ScrollableDialog { XamlRoot = root, FontFamily = Typeface, Title = "支持我",
            Content = body,
            CloseButtonText = "关闭", DefaultButton = ContentDialogButton.Close };
        FitCode();
        root.Changed += OnRootChanged;
        try { await dialog.ShowAsync(); }
        finally { root.Changed -= OnRootChanged; }
    }

    private sealed class ScrollableDialog : ContentDialog
    {
        protected override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (GetTemplateChild("ContentScrollViewer") is ScrollViewer scroll)
            {
                scroll.VerticalScrollMode = ScrollMode.Enabled;
                scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        }
    }

    private static Grid AboutActionRow(TextBlock label, Button action)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        label.VerticalAlignment = VerticalAlignment.Center;
        action.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(action, 1);
        row.Children.Add(label);
        row.Children.Add(action);
        return row;
    }

    private static Border AboutCard(FrameworkElement image, StackPanel text)
    {
        var row = new Grid { ColumnSpacing = 16, Padding = new Thickness(4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(image);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return Card(row);
    }

    private Border LocationCard(Game game, SaveLocation location)
    {
        var state = location.State switch
        {
            SaveState.Available => "已匹配文件",
            SaveState.Empty => "未见存档",
            SaveState.Review => "待确认",
            SaveState.Unreadable => "无法读取",
            _ => "目录未创建"
        };
        var open = Action("打开文件夹", () => Open(location.Path), enabled: location.CanOpen);
        var caption = Actions(SystemIcon(FolderOpenGlyph), Label("打开文件夹", 14));
        caption.Margin = new Thickness(0);
        open.Content = caption;
        AutomationProperties.SetName(open, "打开文件夹");
        var actions = Actions(Action("复制路径", () =>
        {
            var clipboard = new DataPackage();
            clipboard.SetText(location.Path);
            Clipboard.SetContent(clipboard);
            Notify("已复制存档路径", InfoBarSeverity.Success);
            return Task.CompletedTask;
        }), open,
            Action("备份", async () =>
            {
                var zip = await Task.Run(() => Snapshots.Create(game, location, settings.BackupDirectory));
                Notify("备份完成 · " + Path.GetFileName(zip), InfoBarSeverity.Success);
            }, accent: true, enabled: location.CanBackup));
        var labels = new Grid { ColumnSpacing = 9 };
        labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        labels.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        labels.Children.Add(Label(location.Label, 16, bold: true));
        var status = Label(state, 12, muted: true);
        Grid.SetColumn(status, 1);
        labels.Children.Add(status);
        var contents = Group(labels, PathLabel(location.Path));
        contents.Children.Add(actions);
        var evidence = Group(Label(location.Evidence, 13, muted: true));
        if (location.Files.Length > 0)
            evidence.Children.Add(Label($"{location.Files.Length} 个匹配文件 · {string.Join("、", location.Files.Take(3).Select(Path.GetFileName))}", 12, muted: true));
        contents.Children.Add(new Expander { Header = "识别依据", FontFamily = Typeface, Content = evidence,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        return Card(contents);
    }

    private void RenderHistory()
    {
        detail.Children.Add(Group(PathLabel(settings.BackupDirectory), Actions(
            Action("打开目录", () => { Settings.OpenFolder(settings.BackupDirectory); return Task.CompletedTask; }, enabled: Directory.Exists(settings.BackupDirectory)),
            Action("更改目录", async () =>
            {
                var path = await PickFolder(settings.BackupDirectory);
                if (path is null) return;
                settings = Settings.Update(latest => latest with { BackupDirectory = path });
                snapshots = await Task.Run(() => Snapshots.Find(path));
                Render();
            }))));
        if (snapshots.Count == 0) detail.Children.Add(Card(Label("暂无备份", 14, muted: true)));
        foreach (var item in snapshots)
            detail.Children.Add(Card(Group(Label(item.Game + "  ·  " + item.Label, 17, bold: true),
                Label($"{item.Created:yyyy-MM-dd HH:mm:ss}  ·  {item.Files} 个文件" + (item.BeforeRestore ? "  ·  还原前备份" : ""), 12, muted: true),
                PathLabel(item.Path), Actions(Action("还原", () => RestoreBackup(item), accent: true),
                    Action("打开 ZIP", () => { Settings.OpenBackup(item.Path); return Task.CompletedTask; })))));
    }

    private async Task RestoreBackup(SnapshotEntry item)
    {
        var choices = scan.Games.Where(g => string.Equals(g.Title, item.Game, StringComparison.OrdinalIgnoreCase))
            .SelectMany(g => g.Locations).Where(l => !l.Review && l.State != SaveState.Unreadable &&
                string.Equals(l.Label, item.Label, StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? target = choices.Count == 1 ? choices[0] : null;
        while (true)
        {
            var select = new ComboBox { FontFamily = Typeface, ItemsSource = choices.ToArray(),
                HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "请选择存档目录", SelectedItem = target };
            var body = Group(Label(item.Game + " · " + item.Label, 16, bold: true),
                Label($"{item.Created:yyyy-MM-dd HH:mm:ss}  ·  {item.Files} 个文件", 13, muted: true),
                Label("还原到", 14));
            if (choices.Count > 1) body.Children.Add(select);
            var path = PathLabel(target ?? "请选择本机存档目录");
            body.Children.Add(path);
            body.Children.Add(Label("请先关闭游戏。同名文件会先备份再覆盖，其他文件保留。", 13));
            var dialog = new ContentDialog { XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "还原备份",
                Content = body, PrimaryButtonText = "还原", SecondaryButtonText = "选择目录", CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close, IsPrimaryButtonEnabled = target is not null };
            select.SelectionChanged += (_, _) =>
            {
                if (select.SelectedItem is not string selected) return;
                target = selected;
                path.Text = selected;
                dialog.IsPrimaryButtonEnabled = true;
            };
            var answer = await dialog.ShowAsync();
            if (answer == ContentDialogResult.Secondary)
            {
                var picked = await PickFolder(target ?? "");
                if (picked is not null)
                {
                    target = picked;
                    if (!choices.Contains(picked, StringComparer.OrdinalIgnoreCase)) choices.Add(picked);
                }
                continue;
            }
            if (answer != ContentDialogResult.Primary || target is null) return;
            var safety = await Task.Run(() => Snapshots.Restore(item, target, settings.BackupDirectory));
            snapshots = await Task.Run(() => Snapshots.Find(settings.BackupDirectory));
            await RefreshLibrary();
            Notify(safety is null ? "还原完成" : "还原完成，覆盖前的文件已保存到备份记录。", InfoBarSeverity.Success);
            return;
        }
    }

    private void Notify(string message, InfoBarSeverity severity)
    {
        notice.Message = message;
        notice.Severity = severity;
        notice.IsOpen = true;
    }

    private Button Action(string text, Func<Task> handler, bool accent = false, bool enabled = true)
    {
        var button = new Button { Content = text, FontFamily = Typeface, IsEnabled = enabled };
        if (accent && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style value)
            button.Style = value;
        button.Click += async (_, _) => await Execute(handler);
        return button;
    }

    private static FontIcon SystemIcon(string glyph) => new() { Glyph = glyph, FontSize = 16,
        FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"] };

    private static TextBlock Label(string value, double size, bool bold = false, bool muted = false) =>
        new() { Text = value, FontSize = size, Opacity = muted ? .76 : 1, TextWrapping = TextWrapping.Wrap,
            FontFamily = Typeface, FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };

    private static TextBlock PathLabel(string value)
    {
        var label = Label(value, 13, muted: true);
        label.IsTextSelectionEnabled = true;
        return label;
    }

    private static StackPanel Group(params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 7 };
        foreach (var element in children) panel.Children.Add(element);
        return panel;
    }

    private static StackPanel Actions(params UIElement[] children)
    {
        var panel = Group(children);
        panel.Orientation = Orientation.Horizontal;
        panel.Margin = new Thickness(0, 2, 0, 0);
        return panel;
    }

    private static Border Card(UIElement child)
    {
        var border = (Border)XamlReader.Load("""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    Background="{ThemeResource CardBackgroundFillColorDefaultBrush}"
                    BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}"
                    BorderThickness="1" CornerRadius="8" Padding="13" />
            """);
        border.Child = child;
        return border;
    }
}
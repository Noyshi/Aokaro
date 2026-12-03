// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private readonly Dictionary<string, GameMetadata?> metadata = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim metadataGate = new(1, 1);
    private readonly CancellationTokenSource metadataLifetime = new();
    private bool fetchingMetadata;
    private TaskCompletionSource<bool>? metadataIdle;
    private bool optimizingArtwork;
    private string? homeSelection;
    private FrameworkElement? homeScrim;
    private FrameworkElement? homeScene;
    private Action<Game>? homeRefresh;
    private Action? homePlaybackChanged;
    private readonly HashSet<string> artworkRepairTried = new(StringComparer.OrdinalIgnoreCase);

    private GameMetadata? CachedDetails(Game game)
    {
        if (!metadata.TryGetValue(game.Folder, out var data))
            metadata[game.Folder] = data = Metadata.Read(game);
        return data;
    }

    private bool NeedsArtworkRepair(Game game)
    {
        var data = CachedDetails(game);
        return data is { Cover: null, Banner: null, ArtworkVersion: 0 } &&
            string.Equals(data.Source, "VNDB", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(data.Page);
    }

    private string LocalTitle(Game game) =>
        Metadata.Simplify(game.SteamAppId is null ? game.EngineTitle ?? game.Title : game.Title);

    private GameMetadata? GameDetails(Game game)
    {
        var original = CachedDetails(game);
        if (settings.CustomizationFor(game.Folder) is not { } edits) return original;
        var data = original ?? new GameMetadata(LocalTitle(game), "", "", "", null, []);
        bool hasCustomCover = edits.Cover is not null && Metadata.ImagePath(game, edits.Cover) is not null;
        bool hasCustomBanner = edits.Banner is not null && Metadata.ImagePath(game, edits.Banner) is not null;
        var characters = edits.Characters is { } custom
            ? custom.Where(character => !string.IsNullOrWhiteSpace(character.Name))
                .Select(character => character with
                {
                    Name = character.Name.Trim(),
                    Description = character.Description ?? "",
                    Image = character.Image is not null && Metadata.ImagePath(game, character.Image) is not null
                        ? character.Image : null,
                }).ToArray()
            : data.Characters;
        return data with
        {
            Title = edits.Title ?? data.Title,
            Description = edits.Description ?? data.Description,
            Cover = hasCustomCover ? edits.Cover : data.Cover,
            Banner = hasCustomBanner ? edits.Banner : data.Banner,
            Characters = characters,
            ArtworkVersion = hasCustomCover ? Math.Max(2, data.ArtworkVersion) : data.ArtworkVersion,
            CoverSource = hasCustomCover ? null : data.CoverSource,
            DescriptionSource = edits.Description is not null ? null : data.DescriptionSource,
        };
    }

    private string DisplayTitle(Game game) => GameDetails(game)?.Title ?? LocalTitle(game);

    private static Border Artwork(Game game, string? key, double height, string? name = null, bool fill = false)
    {
        var frame = (Border)XamlReader.Load("""
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    Background="{ThemeResource CardBackgroundFillColorSecondaryBrush}" CornerRadius="8" />
            """);
        frame.Height = height;
        if (Metadata.ImagePath(game, key) is { } path)
        {
            var bitmap = new BitmapImage(new Uri(path)) { DecodePixelHeight = (int)height * 2 };
            if (fill)
            {
                var placeholderBackground = frame.Background;
                frame.Background = new ImageBrush
                {
                    ImageSource = bitmap, Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center,
                };
                bitmap.ImageFailed += async (_, _) =>
                {
                    if (await WebpDisplayFallback(path, (int)height * 2) is { } fallback)
                    {
                        ((ImageBrush)frame.Background).ImageSource = fallback;
                        return;
                    }
                    frame.Background = placeholderBackground;
                    frame.Child = Placeholder(height);
                };
            }
            else
            {
                var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
                if (name is not null) AutomationProperties.SetName(image, name);
                image.ImageFailed += async (_, _) =>
                {
                    if (await WebpDisplayFallback(path, (int)height * 2) is { } fallback) image.Source = fallback;
                    else frame.Child = Placeholder(height);
                };
                frame.Child = image;
            }
        }
        else frame.Child = Placeholder(height);
        return frame;
    }

    private static ImageSource? placeholderLogo;

    internal static FrameworkElement HomePlaceholder()
    {
        var logo = new Image
        {
            Source = placeholderLogo ??= EmbeddedAssets.Image("Aokaro.png", 192),
            Stretch = Stretch.Uniform,
            Width = 120,
            Height = 120,
            Margin = new Thickness(0, 0, 72, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = .92,
        };
        return new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
            Children = { logo },
        };
    }

    private static FrameworkElement Placeholder(double height)
    {
        var logo = new Image
        {
            Source = placeholderLogo ??= EmbeddedAssets.Image("Aokaro.png", 192),
            Stretch = Stretch.Uniform,
            Width = Math.Clamp(height * .36, 32, 92),
            Height = Math.Clamp(height * .36, 32, 92),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
            Children = { logo },
        };
    }

    private static async Task<ImageSource?> WebpDisplayFallback(string path, int longestSide)
    {
        if (!path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var decoded = await Task.Run(() => ArtworkEncoding.ReadWebpPixels(path, longestSide, CancellationToken.None));
            if (decoded is not { } image) return null;
            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(image.Pixels),
                BitmapPixelFormat.Bgra8, image.Width, image.Height, BitmapAlphaMode.Premultiplied);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            return source;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException) { return null; }
    }

    private void RenderHome()
    {
        if (scan.Games.Count == 0)
        {
            var empty = Group(Label("还没有添加游戏", 26), Label("添加游戏目录后，可从首页浏览已缓存的作品元数据。", 14, muted: true));
            var add = new Button { Content = "添加游戏", FontFamily = Typeface, Flyout = AddMenu() };
            empty.Children.Add(add);
            detail.Children.Add(Card(empty));
            return;
        }

        var background = new Grid { IsHitTestVisible = false };
        var featured = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 16, 24, 0) };
        var carousel = new Canvas { Height = 205 };
        var frame = HomeScene(background, featured, carousel);
        detail.Children.Add(frame);
        AttachHomeCarousel(frame, carousel, background, featured);
    }

    private FrameworkElement HomeScene(Grid background, Grid featured, Canvas carousel)
    {
        var scene = new Grid { RequestedTheme = ElementTheme.Dark,
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 24, 31, 42)) };
        scene.Children.Add(background);
        var scrim = (FrameworkElement)XamlReader.Load("""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" IsHitTestVisible="False">
                <Grid.Background>
                    <LinearGradientBrush StartPoint="0,0" EndPoint="1,0.38">
                        <GradientStop Color="#F3121820" Offset="0"/>
                        <GradientStop Color="#B0121820" Offset="0.44"/>
                        <GradientStop Color="#18121820" Offset="1"/>
                    </LinearGradientBrush>
                </Grid.Background>
                <Grid>
                    <Grid.Background>
                        <LinearGradientBrush StartPoint="0,0" EndPoint="0,1">
                            <GradientStop Color="#00121820" Offset="0.40"/>
                            <GradientStop Color="#ED121820" Offset="1"/>
                        </LinearGradientBrush>
                    </Grid.Background>
                </Grid>
            </Grid>
            """);
        scene.Children.Add(scrim);
        homeScrim = scrim;
        homeScene = scene;
        var foreground = new Grid { RowSpacing = 10 };
        foreground.RowDefinitions.Add(new RowDefinition());
        foreground.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreground.Children.Add(featured);
        carousel.Margin = new Thickness(16, 0, 16, 10);
        Grid.SetRow(carousel, 1);
        foreground.Children.Add(carousel);
        scene.Children.Add(foreground);
        void Resize(object sender, SizeChangedEventArgs args) => scene.Height = Math.Max(505, args.NewSize.Height - 8);
        scene.Height = Math.Max(505, detailScroll.ActualHeight - 8);
        detailScroll.SizeChanged += Resize;
        var frame = new Border { Child = scene, CornerRadius = new CornerRadius(12) };
        frame.Unloaded += (_, _) => detailScroll.SizeChanged -= Resize;
        return frame;
    }

    private void UpdateGameView(Game game)
    {
        UpdateLibraryTile(game);
        if (IsLibraryPage(currentPage)) RefreshCards();
        homeRefresh?.Invoke(game);
        if (currentPage == Page.Game && string.Equals(selectedPath, game.Folder, StringComparison.OrdinalIgnoreCase))
        {
            var offset = detailScroll.VerticalOffset;
            Render();
            ScrollTo(offset);
        }
    }

    private IProgress<GameMetadata> PublishCoverWhenReady(Game game, CancellationTokenSource job) =>
        new Progress<GameMetadata>(snapshot =>
        {
            if (closing || !ReferenceEquals(activeMetadataJob, job)) return;
            metadata[game.Folder] = snapshot;
            UpdateLibraryTile(game);
        });

    private void OpenGameDetails(Game game, bool fromHome = false)
    {
        if (IsLibraryPage(currentPage)) libraryOffset = detailScroll.VerticalOffset;
        detailsOriginPage = fromHome ? Page.Home : currentPage;
        selectedPath = game.Folder;
        currentPage = Page.Game;
        notice.IsOpen = false;
        Render();
        ScrollTo(0);
        back.Focus(FocusState.Programmatic);
    }

    private FrameworkElement GameHero(Game game)
    {
        var data = GameDetails(game);
        var entry = settings.EntryFor(game.Folder);
        var work = new Grid { ColumnSpacing = 18 };
        work.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var cover = Artwork(game, data?.CardCover, 232, "作品封面");
        cover.Width = 164;
        cover.VerticalAlignment = VerticalAlignment.Top;
        work.Children.Add(cover);
        var info = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(Label(DisplayTitle(game), 28, bold: true));
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Chip(chips, game.Engine);
        if (data?.Publisher is { Length: > 0 } publisher) Chip(chips, publisher);
        if (entry?.Favorite == true) Chip(chips, "已收藏");
        if (entry?.Completed == true) Chip(chips, "已通关");
        if (data?.Source is { Length: > 0 } source) Chip(chips, source);
        info.Children.Add(chips);
        info.Children.Add(Label(PlaySummary(game), 14, muted: true));
        info.Children.Add(PathLabel(game.Folder));
        info.Children.Add(Actions(
            Action("启动游戏", () => LaunchGame(game), accent: true),
            Action("游戏目录", () => Open(game.Folder)), SaveFolderButton(game), MatchMetadataButton(game),
            Action(Metadata.IsLocked(game) ? "解锁元数据" : "锁定元数据",
                () => ToggleMetadataLock(game), enabled: CachedDetails(game) is not null)));
        Grid.SetColumn(info, 1);
        work.Children.Add(info);
        return Card(work);
    }

    private static void Chip(StackPanel row, string text)
    {
        row.Children.Add(new Border
        {
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(9, 4, 9, 4),
            Child = Label(text, 12),
        });
    }

    private FrameworkElement GameFacts(Game game)
    {
        var data = GameDetails(game);
        var entry = settings.EntryFor(game.Folder);
        var play = settings.PlayRecordFor(game.Folder);
        var active = playSessions.GetValueOrDefault(game.Folder);
        long seconds = play.Seconds + (long)(active?.Elapsed.TotalSeconds ?? 0);
        var rows = new (string Name, string Value)[]
        {
            ("发行商", data?.Publisher is { Length: > 0 } publisher ? publisher : (game.LocalCompany ?? "—")),
            ("引擎", game.Engine),
            ("添加时间", entry?.AddedAt is { } added ? added.ToLocalTime().ToString("yyyy-MM-dd") : "—"),
            ("最近游玩", play.LastPlayed is { } last ? last.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—"),
            ("总时长", Duration(seconds)),
            ("启动次数", play.Launches + " 次"),
            ("收藏", entry?.Favorite == true ? "是" : "否"),
            ("通关", entry?.Completed == true ? "是" : "否"),
        };
        var table = new Grid { ColumnSpacing = 20, RowSpacing = 7, HorizontalAlignment = HorizontalAlignment.Stretch };
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int index = 0; index < rows.Length; index++)
        {
            if (index % 2 == 0) table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            int column = index % 2 * 2;
            var name = Label(rows[index].Name, 13, muted: true);
            var value = Label(rows[index].Value, 14);
            Grid.SetColumn(name, column);
            Grid.SetColumn(value, column + 1);
            Grid.SetRow(name, index / 2);
            Grid.SetRow(value, index / 2);
            table.Children.Add(name);
            table.Children.Add(value);
        }
        var marks = Actions(
            Action(entry?.Favorite == true ? "取消收藏" : "加入收藏", () => ToggleMark(game, LibraryViewKind.Favorites)),
            Action(entry?.Completed == true ? "取消通关" : "标记通关", () => ToggleMark(game, LibraryViewKind.Completed)));
        return Card(Group(Actions(Label("资料概览", 20, bold: true), marks), table));
    }

    private Task ToggleMark(Game game, LibraryViewKind mark)
    {
        settings = Settings.Update(latest => latest.ToggleGameMark(game.Folder, mark));
        RefreshCards();
        Render();
        return Task.CompletedTask;
    }

    private FrameworkElement GameSaves(Game game)
    {
        var slots = Group();
        if (game.Locations.Count == 0)
            slots.Children.Add(Label("尚未识别到存档位置。可以手动添加，或在游戏目录中确认存档文件夹。", 14, muted: true));
        foreach (var location in game.Locations) slots.Children.Add(LocationCard(game, location));
        var add = Action("添加位置", async () =>
        {
            var path = await PickFolder(game.Folder);
            if (path is null) return;
            settings = Settings.Update(latest =>
            {
                latest.Manual.TryGetValue(game.Folder, out var paths);
                latest.Manual[game.Folder] = (paths ?? []).Append(path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                return latest;
            });
            await RefreshLibrary();
        });
        var header = Actions(Label("存档位置", 20, bold: true), Label(game.Locations.Count + " 个", 13, muted: true), add);
        return Card(Group(header, slots));
    }

    private void RenderGameMetadata(Game game)
    {
        var data = GameDetails(game);
        bool customized = settings.CustomizationFor(game.Folder) is not null;
        var edit = Action(customized ? "编辑自定义资料" : "自定义资料", () => EditGameDetails(game));
        var heading = Actions(Label(customized ? "作品资料 · 自定义" : "作品资料", 20, bold: true), edit);
        if (data is null)
        {
            detail.Children.Add(Card(Group(heading, Label("暂无作品简介", 14, muted: true))));
            return;
        }
        var about = Group(heading);
        if (customized) about.Children.Add(Label("名称、简介、封面和角色可以使用你自己的资料。", 12, muted: true));
        if (data.Description is { Length: > 0 } description)
        {
            about.Children.Add(Label("简介", 17, bold: true));
            about.Children.Add(Label(description, 15));
        }
        var links = Actions();
        if (Uri.TryCreate(data.Page, UriKind.Absolute, out var source) && source.Scheme == "https")
            links.Children.Add(new HyperlinkButton
            {
                Content = data.Source is { Length: > 0 } name ? "在 " + name + " 查看来源" : "查看来源",
                NavigateUri = source, FontFamily = Typeface,
            });
        if (links.Children.Count > 0) about.Children.Add(links);
        var attribution = new StackPanel { Spacing = 2, Margin = new Thickness(0, 4, 0, 0) };
        if (data.CoverSource is { } coverSource)
            attribution.Children.Add(Label("封面来源 · " + coverSource, 12, muted: true));
        if (data.DescriptionSource is { } descriptionSource)
            attribution.Children.Add(Label("简介来源 · " + descriptionSource, 12, muted: true));
        if (attribution.Children.Count > 0) about.Children.Add(attribution);
        if (data.Characters.Length > 0)
        {
            about.Children.Add(Label("主要角色 · " + data.Characters.Length, 18, bold: true));
            foreach (var character in data.Characters)
            {
                var text = Group(Label(character.Name, 16, bold: true));
                if (character.Description is { Length: > 0 } characterDescription)
                    text.Children.Add(Label(characterDescription, 14));
                text.VerticalAlignment = VerticalAlignment.Center;
                var portrait = Artwork(game, character.Image, 96, character.Name);
                portrait.Width = 68;
                portrait.HorizontalAlignment = HorizontalAlignment.Left;
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(portrait);
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                about.Children.Add(new Border
                {
                    Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10),
                    Child = row,
                });
            }
        }
        detail.Children.Add(Card(about));
    }

    private bool openingMetadataMatch;

    private Button MatchMetadataButton(Game game)
    {
        var button = new Button { Content = "匹配元数据", FontFamily = Typeface, IsEnabled = !Metadata.IsLocked(game) };
        button.Click += async (_, _) =>
        {
            if (busy || openingMetadataMatch) return;
            openingMetadataMatch = true;
            button.IsEnabled = false;
            try { await MatchGame(game, button); }
            catch (OperationCanceledException) when (closing) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or
                InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                if (!closing) Notify(error.Message, InfoBarSeverity.Error);
            }
            finally
            {
                openingMetadataMatch = false;
                if (!closing)
                {
                    button.Content = "匹配元数据";
                    button.IsEnabled = !Metadata.IsLocked(game);
                }
            }
        };
        return button;
    }

    private async Task MatchGame(Game game, Button button)
    {
        if (Metadata.IsLocked(game)) return;
        var method = new ComboBox { Header = "匹配方式", FontFamily = Typeface, HorizontalAlignment = HorizontalAlignment.Stretch };
        method.Items.Add("自动匹配");
        var currentSource = CachedDetails(game)?.Page;
        if (Uri.TryCreate(currentSource, UriKind.Absolute, out var existingPage) && existingPage.Scheme == Uri.UriSchemeHttps)
            method.Items.Add("刷新当前来源");
        foreach (var source in Metadata.OrderedProviders(settings)) method.Items.Add(source);
        method.Items.Add("作品链接");
        var input = new TextBox { FontFamily = Typeface, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(input, "作品编号或链接");
        var dialog = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "匹配元数据",
            Content = Group(Label(DisplayTitle(game), 16, bold: true), method, input),
            PrimaryButtonText = "获取元数据", CloseButtonText = "取消",
        };
        bool ByLink() => Equals(method.SelectedItem, "作品链接");
        bool RefreshSource() => Equals(method.SelectedItem, "刷新当前来源");
        void UpdateInput()
        {
            input.Visibility = method.SelectedIndex == 0 || RefreshSource() ? Visibility.Collapsed : Visibility.Visible;
            input.Header = ByLink() ? "作品链接" : "作品编号";
            input.PlaceholderText = ByLink() ? "粘贴作品详情链接" :
                Equals(method.SelectedItem, Metadata.TouchGalSource) ? "8 位字母或数字" : "只输入链接中的数字";
            dialog.IsPrimaryButtonEnabled = method.SelectedIndex == 0 || RefreshSource() || !string.IsNullOrWhiteSpace(input.Text);
        }
        method.SelectionChanged += (_, _) => UpdateInput();
        input.TextChanged += (_, _) => UpdateInput();
        method.SelectedIndex = 0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var value = input.Text.Trim();
        if (method.SelectedIndex == 0)
        {
            if (Metadata.EnabledProviders(settings).Length == 0)
            {
                Notify("请先在设置中开启元数据来源。", InfoBarSeverity.Informational);
                return;
            }
            forcedMetadata.Add(game.Folder);
            _ = FetchNewMetadata();
            Notify("已加入元数据下载。", InfoBarSeverity.Informational);
            return;
        }
        var cancellation = metadataLifetime.Token;
        button.Content = "正在读取作品";
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        lookup.CancelAfter(TimeSpan.FromSeconds(25));
        GameMetadata result;
        try
        {
            result = RefreshSource() ? await Metadata.FromPage(currentSource!, lookup.Token) : ByLink()
                ? await Metadata.FromPage(value, lookup.Token)
                : await Metadata.FromSourceId((string)method.SelectedItem, value, lookup.Token);
        }
        catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
        { throw new IOException("来源找不到该作品，请检查来源和编号。", error); }
        catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.Forbidden)
        { throw new IOException("来源限制访问该作品，请试用其他元数据来源。", error); }
        catch (HttpRequestException error) { throw new IOException("无法连接元数据来源。", error); }
        catch (System.Text.Json.JsonException error) { throw new IOException("来源返回了无效的元数据。", error); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { throw new IOException("元数据请求超时。"); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
        if (closing || busy || currentPage != Page.Game || selectedPath != game.Folder || Metadata.IsLocked(game)) return;
        var summary = $"{DisplayTitle(game)} ⇢ {result.Title}（{result.Source}）";
        var confirm = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "确认作品",
            Content = Group(Label(summary, 15)),
            PrimaryButtonText = "保存元数据", CloseButtonText = "取消",
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        var status = "已取消或获取失败";
        var gateHeld = false;
        try
        {
            await metadataGate.WaitAsync(cancellation);
            gateHeld = true;
            if (Metadata.IsLocked(game) ||
                !(settings.Members ?? []).Any(member => member.Folder.Equals(game.Folder, StringComparison.OrdinalIgnoreCase))) return;
            using var job = StartMetadataJob();
            var progress = BeginDownload(game);
            var coverReady = PublishCoverWhenReady(game, job);
            metadata[game.Folder] = await Task.Run(() => Metadata.Save(game, result, job.Token, progress, coverReady, replace: true), job.Token);
            status = "已保存";
            UpdateGameView(game);
            Notify("元数据已保存，可离线查看。", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { throw new IOException("元数据下载已取消或超时。"); }
        catch (OperationCanceledException) { }
        finally
        {
            try { if (!closing && downloadingFolder == game.Folder) EndDownload(game, status); }
            finally { if (gateHeld) metadataGate.Release(); }
        }
    }

    private async Task FetchNewMetadata()
    {
        if (fetchingMetadata) return;
        if (requestedMetadata.Count == 0 && forcedMetadata.Count == 0)
        {
            foreach (var game in scan.Games)
                if (NeedsArtworkRepair(game)) requestedMetadata.Add(game.Folder);
        }
        if (requestedMetadata.Count == 0 && forcedMetadata.Count == 0) return;
        fetchingMetadata = true;
        metadataIdle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellation = metadataLifetime.Token;
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var sources = Metadata.EnabledProviders(settings);
                if (sources.Length == 0) break;
                var game = scan.Games.FirstOrDefault(item =>
                    forcedMetadata.Contains(item.Folder) || requestedMetadata.Contains(item.Folder));
                if (game is null) break;
                var force = forcedMetadata.Remove(game.Folder);
                requestedMetadata.Remove(game.Folder);
                var status = "未匹配";
                var attempted = false;
                var gateHeld = false;
                try
                {
                    await metadataGate.WaitAsync(cancellation);
                    gateHeld = true;
                    if (Metadata.IsLocked(game) ||
                        !(settings.Members ?? []).Any(member => member.Folder.Equals(game.Folder, StringComparison.OrdinalIgnoreCase))) continue;
                    sources = Metadata.EnabledProviders(settings);
                    var existing = CachedDetails(game);
                    var repair = NeedsArtworkRepair(game);
                    if (sources.Length == 0 || !force && existing is not null && !repair) continue;
                    if (repair && !force && !artworkRepairTried.Add(game.Folder)) continue;
                    using var job = StartMetadataJob();
                    attempted = true;
                    var progress = BeginDownload(game);
                    var coverReady = PublishCoverWhenReady(game, job);
                    bool mix = settings.MixMetadataSources;
                    var cached = await Task.Run(async () =>
                    {
                        var result = await Metadata.Find(game, sources, job.Token, progress, mix).ConfigureAwait(false);
                        return result is null ? null : await Metadata.Save(game, result, job.Token, progress, coverReady,
                            replace: existing is not null && existing.Page != result.Page).ConfigureAwait(false);
                    }, job.Token);
                    if (cached is null) continue;
                    metadata[game.Folder] = cached;
                    status = "已保存";
                    if (!closing) UpdateGameView(game);
                }
                catch (OperationCanceledException) { status = "已取消或超时"; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
                    System.Text.Json.JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                { status = "获取或保存元数据失败"; }
                finally
                {
                    try
                    {
                        if (!closing && downloadingFolder == game.Folder) EndDownload(game, status);
                        if (!closing)
                        {
                            if (attempted)
                            {
                                if (status == "已保存") unmatchedMetadata.Remove(game.Folder);
                                else if (status is "未匹配" or "获取或保存元数据失败" or "已取消或超时")
                                    unmatchedMetadata.Add(game.Folder);
                            }
                            UpdateLibraryTile(game);
                        }
                    }
                    finally { if (gateHeld) metadataGate.Release(); }
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            fetchingMetadata = false;
            var idle = metadataIdle;
            metadataIdle = null;
            idle?.TrySetResult(true);
        }
    }

    private async Task OptimizeOfflineArtwork()
    {
        if (optimizingArtwork) return;
        optimizingArtwork = true;
        var token = metadataLifetime.Token;
        try
        {
            foreach (var game in scan.Games)
            {
                var gateHeld = false;
                try
                {
                    await metadataGate.WaitAsync(token);
                    gateHeld = true;
                    if (!(settings.Members ?? []).Any(member => member.Folder.Equals(game.Folder, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    var optimized = await Task.Run(() => Metadata.OptimizeCachedArtwork(game, token), token);
                    if (optimized is null || closing) continue;
                    metadata[game.Folder] = optimized;
                    UpdateGameView(game);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    InvalidOperationException or System.Runtime.InteropServices.COMException) { }
                finally { if (gateHeld) metadataGate.Release(); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { optimizingArtwork = false; }
    }
}
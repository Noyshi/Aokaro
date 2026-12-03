// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.System;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private const double HomeCoverBaseStride = 128;
    private const double SmallCoverScale = 0.8875;
    private double homeCoverScale = 1;
    private static readonly TimeSpan CarouselMotion = TimeSpan.FromMilliseconds(340);

    private void AttachHomeCarousel(FrameworkElement frame, Canvas viewport, Grid background, Grid featured)
    {
        var games = scan.Games.ToArray();
        var current = Array.FindIndex(games, game => string.Equals(homeSelection, game.Folder, StringComparison.OrdinalIgnoreCase));
        current = Math.Max(0, current);
        viewport.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        double stride = HomeCoverBaseStride * homeCoverScale;
        var strip = new Canvas { Width = games.Length * stride, Height = viewport.Height,
            RenderTransform = new TranslateTransform() };
        var shift = (TranslateTransform)strip.RenderTransform;
        viewport.Clip = new RectangleGeometry();
        viewport.SizeChanged += (_, args) =>
            ((RectangleGeometry)viewport.Clip).Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height);
        viewport.Children.Add(strip);
        AutomationProperties.SetName(viewport, "游戏封面");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        var buttons = new Button[games.Length];
        var loadedCovers = new HashSet<int>();
        int? departing = null;
        var changedCovers = new HashSet<int>();
        (int Index, bool Backward, bool Focus)? pending = null;
        string? backdropPath = "\0";
        Grid? backdrop = null;
        Grid? pendingBackdrop = null;
        int backdropRevision = 0;

        int At(int offset) => (current + offset + games.Length) % games.Length;

        void LoadVisibleCovers()
        {
            var width = viewport.ActualWidth > 0 ? viewport.ActualWidth : 1200;
            int count = Math.Min(games.Length, (int)Math.Ceiling(width / stride) + 2);
            var wanted = new HashSet<int>();
            for (int offset = -1; offset < count; offset++)
            {
                int index = At(offset);
                wanted.Add(index);
                if (loadedCovers.Add(index)) SetCover(index);
            }
            if (departing is not null) return;
            foreach (var index in loadedCovers.Where(index => !wanted.Contains(index)).ToArray())
            {
                loadedCovers.Remove(index);
                SetCover(index);
            }
        }

        void LayoutCovers()
        {
            for (int offset = 0; offset < buttons.Length; offset++)
            {
                var button = buttons[At(offset)];
                Canvas.SetLeft(button, offset * stride);
                button.IsTabStop = offset == 0;
            }
        }

        void ApplyScale()
        {
            if (buttons.Length == 0 || buttons[0] is null) return;
            var width = viewport.ActualWidth > 0 ? viewport.ActualWidth : 1200;
            var scale = Math.Clamp(Math.Sqrt(width / 1220.0), 1, 1.45);
            var targetHeight = 205 * scale;
            if (Math.Abs(scale - homeCoverScale) < 0.01 && Math.Abs(viewport.Height - targetHeight) < 0.5) return;
            homeCoverScale = scale;
            stride = HomeCoverBaseStride * scale;
            viewport.Height = targetHeight;
            strip.Width = games.Length * stride;
            strip.Height = viewport.Height;
            foreach (var index in loadedCovers.ToArray()) SetCover(index);
            foreach (var button in buttons)
            {
                if (button is null) continue;
                button.Width = stride;
                button.Height = viewport.Height;
            }
            LayoutCovers();
            LoadVisibleCovers();
        }

        void RestartTimer()
        {
            timer.Stop();
            if (frame.IsLoaded && games.Length > 1 && !CarouselPaused) timer.Start();
        }

        void SetCover(int index)
        {
            var game = games[index];
            buttons[index].Content = HomeCover(game, index == current, loadedCovers.Contains(index));
            AutomationProperties.SetName(buttons[index], DisplayTitle(game));
            MarkCover(index);
        }

        void MarkCover(int index)
        {
            var content = (StackPanel)buttons[index].Content;
            var scale = CoverScale(content);
            scale.ScaleX = scale.ScaleY = index == current ? 1 : SmallCoverScale;
            ((TextBlock)content.Children[1]).FontSize = (index == current ? 15 : 14) * homeCoverScale;
            AutomationProperties.SetItemStatus(buttons[index], index == current ? "当前展示" : "");
        }

        // Use a white Aokaro placeholder until a landscape or cover image is available.
        void UpdateBackdrop(Game game, bool animate)
        {
            var data = GameDetails(game);
            var path = Metadata.HomeImagePath(game, data);
            var coverPath = Metadata.ImagePath(game, data?.Cover);
            // The hero always keeps its dark gradient scrim; the white placeholder
            // is only the artwork layer underneath it.
            if (homeScrim is not null) homeScrim.Visibility = Visibility.Visible;
            if (homeScene is not null) homeScene.RequestedTheme = ElementTheme.Dark;
            if (path == backdropPath) return;
            backdropPath = path;
            int revision = ++backdropRevision;
            if (pendingBackdrop is not null)
            {
                background.Children.Remove(pendingBackdrop);
                pendingBackdrop = null;
            }
            var next = new Grid
            {
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 24, 31, 42)),
            };
            async Task Show()
            {
                if (revision != backdropRevision) return;
                var previous = backdrop;
                backdrop = next;
                next.Opacity = animate && previous is not null ? 0 : 1;
                background.Children.Add(next);
                if (next.Opacity == 0)
                {
                    var fade = new Storyboard();
                    Tween(fade, next, "Opacity", 0, 1);
                    await RunCarouselMotion(fade);
                    next.Opacity = 1;
                }
                if (previous is not null) background.Children.Remove(previous);
            }
            if (path is null)
            {
                next.Background = new SolidColorBrush(Microsoft.UI.Colors.White);
                next.Children.Add(HomePlaceholder());
                _ = Show();
                return;
            }
            var image = new Image { Stretch = Stretch.UniformToFill };
            next.Children.Add(image);
            // The image has to enter the visual tree before WinUI decodes it.
            next.Opacity = 0;
            pendingBackdrop = next;
            background.Children.Add(next);
            var loadingPath = path;
            async Task Reveal()
            {
                image.ImageOpened -= Ready;
                image.ImageFailed -= Failed;
                background.Children.Remove(next);
                if (ReferenceEquals(pendingBackdrop, next)) pendingBackdrop = null;
                await Show();
            }
            async void Ready(object sender, RoutedEventArgs args) => await Reveal();
            async void Failed(object sender, ExceptionRoutedEventArgs args)
            {
                if (await WebpDisplayFallback(loadingPath, 1920) is { } fallback)
                {
                    image.ImageOpened -= Ready;
                    image.ImageFailed -= Failed;
                    image.Source = fallback;
                }
                else if (revision == backdropRevision && coverPath is not null && loadingPath != coverPath)
                {
                    loadingPath = coverPath;
                    image.Source = new BitmapImage(new Uri(loadingPath)) { DecodePixelWidth = 1920 };
                    return;
                }
                else
                {
                    next.Children.Clear();
                    next.Background = new SolidColorBrush(Microsoft.UI.Colors.White);
                    next.Children.Add(HomePlaceholder());
                    if (homeScrim is not null) homeScrim.Visibility = Visibility.Visible;
                    if (homeScene is not null) homeScene.RequestedTheme = ElementTheme.Dark;
                }
                await Reveal();
            }
            image.ImageOpened += Ready;
            image.ImageFailed += Failed;
            image.Source = new BitmapImage(new Uri(path)) { DecodePixelWidth = 1920 };
        }

        UIElement Present(Game game)
        {
            var data = GameDetails(game);
            var description = Label(data?.Description is { Length: > 0 } value ? value : "暂无作品简介，可匹配元数据。", 15);
            description.MaxLines = 4;
            description.MaxWidth = 670;
            description.HorizontalAlignment = HorizontalAlignment.Left;
            description.TextTrimming = TextTrimming.CharacterEllipsis;
            var title = Label(DisplayTitle(game), 38, bold: true);
            UIElement heading = title;
            if (game.SteamAppId is not null)
            {
                var row = new Grid { ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Left };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var steam = SteamBadge();
                steam.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(steam, 1);
                row.Children.Add(title);
                row.Children.Add(steam);
                heading = row;
            }
            var content = Group(heading, Label(PlaySummary(game), 13), description,
                Actions(Action("启动游戏", () => LaunchGame(game), accent: true),
                    Action("游戏详情", () => { OpenGameDetails(game, fromHome: true); return Task.CompletedTask; })));
            content.VerticalAlignment = VerticalAlignment.Center;
            return content;
        }

        async void Select(int index, bool backward = false, bool focus = false)
        {
            try { await SelectCore(index, backward, focus); }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(error);
                departing = null;
                pending = null;
                shift.X = 0;
                featured.Children.Clear();
                featured.Children.Add(Present(games[current]));
            }
        }

        async Task SelectCore(int index, bool backward = false, bool focus = false)
        {
            RestartTimer();
            if (departing is not null)
            {
                pending = (index, backward, focus);
                return;
            }
            if (index == current) return;
            var previous = current;
            var distance = (index - previous + games.Length) % games.Length;
            if (backward) distance -= games.Length;
            var animate = uiSettings.AnimationsEnabled;
            var game = games[index];
            var oldInfo = featured.Children[0];
            var newInfo = Present(game);
            var ghostCovers = new List<UIElement>();
            current = index;
            homeSelection = game.Folder;
            departing = previous;
            UpdateBackdrop(game, animate);
            LoadVisibleCovers();

            if (animate)
            {
                // Duplicate only the tiles entering at the wrap edge. The live buttons stay
                // attached, so their identities and keyboard focus survive the rotation.
                FrameworkElement? entering = null;
                for (int offset = Math.Min(0, distance); offset < Math.Max(0, distance); offset++)
                {
                    var ghost = HomeCover(games[(previous + offset + games.Length) % games.Length], false);
                    ghost.IsHitTestVisible = false;
                    AutomationProperties.SetAccessibilityView(ghost, AccessibilityView.Raw);
                    ghost.Measure(new Size(stride, viewport.Height));
                    Canvas.SetTop(ghost, viewport.Height - ghost.DesiredSize.Height);
                    Canvas.SetLeft(ghost, (distance > 0 ? games.Length + offset : offset) * stride);
                    strip.Children.Add(ghost);
                    ghostCovers.Add(ghost);
                    if (distance < 0 && offset == distance) entering = ghost;
                }
                oldInfo.IsHitTestVisible = false;
                newInfo.Opacity = 0;
                featured.Children.Add(newInfo);
                var motion = new Storyboard();
                Tween(motion, shift, "X", 0, -distance * stride);
                var half = CarouselMotion / 2;
                Tween(motion, oldInfo, "Opacity", 1, 0, duration: half);
                Tween(motion, newInfo, "Opacity", 0, 1, duration: half, delay: half);
                ScaleCover(motion, (StackPanel)buttons[previous].Content, 1, SmallCoverScale);
                ScaleCover(motion, (StackPanel)(entering ?? buttons[current].Content), SmallCoverScale, 1);
                try { await RunCarouselMotion(motion); }
                finally { foreach (var ghost in ghostCovers) strip.Children.Remove(ghost); }
            }

            LayoutCovers();
            shift.X = 0;
            MarkCover(previous);
            MarkCover(current);
            foreach (var changed in changedCovers) SetCover(changed);
            featured.Children.Clear();
            newInfo.Opacity = 1;
            featured.Children.Add(changedCovers.Contains(current) ? Present(game) : newInfo);
            changedCovers.Clear();
            UpdateBackdrop(game, animate);
            departing = null;
            LoadVisibleCovers();
            if (focus && frame.IsLoaded) buttons[current].Focus(FocusState.Keyboard);
            var next = pending;
            pending = null;
            if (next is { } target && frame.IsLoaded) Select(target.Index, target.Backward, target.Focus);
        }

        UpdateBackdrop(games[current], false);
        for (int index = 0; index < games.Length; index++)
        {
            var target = index;
            var button = buttons[index] = new Button
            {
                Width = stride, Height = viewport.Height,
                Style = (Style)Application.Current.Resources["HomeCoverButtonStyle"],
            };
            SetCover(index);
            button.Click += (_, _) => Select(target, focus: button.FocusState == FocusState.Keyboard);
            strip.Children.Add(button);
        }
        ApplyScale();
        LoadVisibleCovers();
        viewport.SizeChanged += (_, _) => { ApplyScale(); LoadVisibleCovers(); };
        LayoutCovers();
        homeSelection = games[current].Folder;
        featured.Children.Add(Present(games[current]));
        homeRefresh = game =>
        {
            var index = Array.FindIndex(games, item => string.Equals(item.Folder, game.Folder, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return;
            if (departing is not null && (index == departing || index == current))
            {
                changedCovers.Add(index);
                return;
            }
            SetCover(index);
            if (index != current) return;
            UpdateBackdrop(game, false);
            featured.Children.Clear();
            featured.Children.Add(Present(game));
        };

        homePlaybackChanged = RestartTimer;
        frame.Loaded += (_, _) => RestartTimer();
        frame.Unloaded += (_, _) => timer.Stop();
        timer.Tick += (_, _) =>
        {
            if (departing is not null || busy || CarouselPaused || !frame.IsLoaded || currentPage != Page.Home) return;
            if (FocusManager.GetFocusedElement(frame.XamlRoot) is not Control { FocusState: FocusState.Keyboard } focused)
            {
                Select(At(1));
                return;
            }
            for (DependencyObject? element = focused; element is not null; element = VisualTreeHelper.GetParent(element))
                if (ReferenceEquals(element, viewport) || ReferenceEquals(element, featured)) return;
            Select(At(1));
        };
        viewport.PointerWheelChanged += (_, args) =>
        {
            if (games.Length < 2) return;
            var properties = args.GetCurrentPoint(viewport).Properties;
            var delta = properties.MouseWheelDelta;
            if (delta == 0) return;
            var backward = properties.IsHorizontalMouseWheel ? delta < 0 : delta > 0;
            Select(At(backward ? -1 : 1), backward);
            args.Handled = true;
        };
        viewport.PreviewKeyDown += (_, args) =>
        {
            if (games.Length < 2 || args.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
            var backward = args.Key == VirtualKey.Left;
            Select(At(backward ? -1 : 1), backward, focus: true);
            args.Handled = true;
        };
    }

    private FrameworkElement HomeCover(Game game, bool selected, bool loadArtwork = true)
    {
        var cardScale = homeCoverScale;
        var art = TaggedCover(game, loadArtwork ? GameDetails(game)?.CardCover : null, 160 * cardScale, includeSteam: false);
        var scale = selected ? 1 : SmallCoverScale;
        art.RenderTransform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
        art.RenderTransformOrigin = new Point(.5, 1);
        var title = Label(DisplayTitle(game), (selected ? 15 : 14) * cardScale, bold: true);
        title.MaxLines = 1;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var panel = Group(art, title);
        panel.Width = 116 * cardScale;
        panel.Margin = new Thickness(6 * cardScale, 0, 6 * cardScale, 9 * cardScale);
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        panel.VerticalAlignment = VerticalAlignment.Bottom;
        return panel;
    }

    private static void ScaleCover(Storyboard motion, StackPanel panel, double from, double to)
    {
        var scale = CoverScale(panel);
        Tween(motion, scale, "ScaleX", from, to);
        Tween(motion, scale, "ScaleY", from, to);
    }

    private static ScaleTransform CoverScale(StackPanel panel) =>
        (ScaleTransform)((FrameworkElement)panel.Children[0]).RenderTransform;

    private static void Tween(Storyboard story, DependencyObject target, string property, double from, double to,
        TimeSpan? duration = null, TimeSpan? delay = null)
    {
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = new Duration(duration ?? CarouselMotion), BeginTime = delay ?? TimeSpan.Zero,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        story.Children.Add(animation);
    }

    private static async Task RunCarouselMotion(Storyboard story)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Complete(object? sender, object e) => finished.TrySetResult();
        story.Completed += Complete;
        try
        {
            story.Begin();
            await Task.WhenAny(finished.Task, Task.Delay(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            story.Completed -= Complete;
            story.Stop();
        }
    }
}

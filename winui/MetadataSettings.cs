// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private void RenderMetadataSettings()
    {
        var enabled = Metadata.EnabledProviders(settings).ToHashSet();
        var cards = new List<Border>();
        var mix = new ToggleSwitch { Header = "混合来源", FontFamily = Typeface, IsOn = settings.MixMetadataSources };
        var mode = Label("", 13, muted: true);
        void UpdateMode()
        {
            var count = Metadata.AvailableProviderCount;
            mix.IsEnabled = enabled.Count == count;
            mode.Text = mix.IsEnabled && mix.IsOn
                ? $"{count} 个来源同时检索。"
                : $"按卡片顺序检索。开启全部 {count} 项可用来源后可混合检索。";
        }
        void SaveOptions()
        {
            try
            {
                var ordered = cards.Select(card => (string)card.Tag).ToArray();
                settings = Settings.Update(latest => latest with
                {
                    EnabledMetadataSources = ordered.Where(enabled.Contains).ToArray(),
                    MetadataProviderOrder = ordered,
                    MixMetadataSources = mix.IsOn,
                });
                UpdateMode();
                _ = FetchNewMetadata();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Render();
                Notify("无法保存元数据来源设置。", InfoBarSeverity.Error);
            }
        }

        var sourceGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, ColumnSpacing = 9, RowSpacing = 8 };
        var providerPanel = Group(Label("元数据来源", 20, bold: true), Label("拖动卡片调整检索顺序", 13, muted: true), sourceGrid);
        int columns = 0;
        void ArrangeCards()
        {
            for (int index = 0; index < cards.Count; index++)
            {
                Grid.SetRow(cards[index], index / columns);
                Grid.SetColumn(cards[index], index % columns);
            }
        }
        void Resize(double width)
        {
            if (width <= 0) return;
            sourceGrid.Width = Math.Min(765, width);
            var next = Math.Clamp((int)(width / 195), 1, 3);
            if (next == columns) return;
            columns = next;
            sourceGrid.ColumnDefinitions.Clear();
            sourceGrid.RowDefinitions.Clear();
            for (int index = 0; index < columns; index++)
                sourceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int index = 0; index * columns < cards.Count; index++)
                sourceGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(58) });
            ArrangeCards();
        }
        void MoveCard(Border card, int index)
        {
            if (index == cards.IndexOf(card) || index < 0 || index >= cards.Count) return;
            cards.Remove(card);
            cards.Insert(index, card);
            ArrangeCards();
            SaveOptions();
        }

        foreach (var name in Metadata.OrderedProviders(settings))
        {
            var provider = new ToggleSwitch
            {
                FontFamily = Typeface, IsOn = enabled.Contains(name), MinWidth = 0,
                OnContent = "", OffContent = "", VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = name != Metadata.TouchGalSource || Metadata.TouchGalConfigured,
            };
            AutomationProperties.SetName(provider, name);
            provider.Toggled += (_, _) =>
            {
                if (provider.IsOn) enabled.Add(name);
                else enabled.Remove(name);
                SaveOptions();
            };
            var handle = new Grid { ColumnSpacing = 8, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            handle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            handle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new Image
            {
                Width = 24, Height = 24, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
                Source = EmbeddedAssets.Image("Provider-" + ProviderIcon(name) + ".png", 48),
            };
            var title = Label(name, 14, bold: true);
            title.VerticalAlignment = VerticalAlignment.Center;
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(title, 1);
            Grid.SetColumn(provider, 1);
            handle.Children.Add(icon);
            handle.Children.Add(title);
            row.Children.Add(handle);
            row.Children.Add(provider);
            var card = Card(row);
            card.Tag = name;
            card.Padding = new Thickness(10, 4, 7, 4);
            AttachProviderDrag(handle, card, sourceGrid, cards, MoveCard);
            var menu = new MenuFlyout();
            foreach (var (text, offset) in new[] { ("前移", -1), ("后移", 1) })
            {
                var move = new MenuFlyoutItem { Text = text, FontFamily = Typeface };
                menu.Opening += (_, _) =>
                {
                    var next = cards.IndexOf(card) + offset;
                    move.IsEnabled = next >= 0 && next < cards.Count;
                };
                move.Click += (_, _) =>
                {
                    MoveCard(card, cards.IndexOf(card) + offset);
                };
                menu.Items.Add(move);
            }
            card.ContextFlyout = menu;
            cards.Add(card);
            sourceGrid.Children.Add(card);
        }

        providerPanel.Loaded += (_, _) => Resize(providerPanel.ActualWidth);
        providerPanel.SizeChanged += (_, args) => Resize(args.NewSize.Width);
        detail.Children.Add(providerPanel);
        mix.Toggled += (_, _) => SaveOptions();
        UpdateMode();
        var automatic = new ToggleSwitch
        {
            Header = "添加游戏时自动获取元数据", FontFamily = Typeface, IsOn = settings.AutoMetadata,
        };
        automatic.Toggled += (_, _) =>
        {
            try
            {
                settings = Settings.Update(latest => latest with { AutoMetadata = automatic.IsOn });
                if (settings.AutoMetadata) _ = FetchNewMetadata();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Render();
                Notify("无法保存自动获取设置。", InfoBarSeverity.Error);
            }
        };
        detail.Children.Add(Card(Group(mix, mode, automatic)));
        detail.Children.Add(Card(Group(Label("TouchGal API", 20, bold: true),
            Label(Metadata.TouchGalConfigured ? "已配置 Token" : "使用前请先配置 Token", 13, muted: true),
            Actions(Action(Metadata.TouchGalConfigured ? "更换 Token" : "配置 Token", ConfigureTouchGal),
                Action("清除 Token", RemoveTouchGalCredential, enabled: Metadata.TouchGalConfigured)))));
        detail.Children.Add(Card(Group(Label("元数据目录", 20, bold: true), PathLabel(Metadata.DirectoryPath),
            Actions(Action("打开目录", () => Open(Metadata.DirectoryPath), enabled: Directory.Exists(Metadata.DirectoryPath)),
                Action("删除未匹配的元数据", DeleteUnmatchedMetadata),
                Action("删除所有元数据", DeleteAllMetadata)))));
    }

    private static void AttachProviderDrag(Grid handle, Border card, Grid parent, List<Border> cards,
        Action<Border, int> move)
    {
        uint? pointer = null;
        Point start = default;
        Border? target = null;
        Brush? targetBrush = null;
        var accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        void SetTarget(Border? next)
        {
            if (ReferenceEquals(target, next)) return;
            if (target is not null) target.BorderBrush = targetBrush;
            target = next;
            if (target is null) return;
            targetBrush = target.BorderBrush;
            target.BorderBrush = accent;
        }
        void Reset()
        {
            pointer = null;
            card.Opacity = 1;
            SetTarget(null);
        }
        handle.PointerPressed += (_, args) =>
        {
            var point = args.GetCurrentPoint(parent);
            if (pointer is not null || !point.Properties.IsLeftButtonPressed || !handle.CapturePointer(args.Pointer)) return;
            pointer = args.Pointer.PointerId;
            start = point.Position;
            args.Handled = true;
        };
        handle.PointerMoved += (_, args) =>
        {
            if (pointer != args.Pointer.PointerId) return;
            var point = args.GetCurrentPoint(parent).Position;
            if (card.Opacity == 1 && Math.Abs(point.X - start.X) < 6 && Math.Abs(point.Y - start.Y) < 6) return;
            card.Opacity = .58;
            SetTarget(cards.FirstOrDefault(candidate => candidate != card &&
                candidate.TransformToVisual(parent).TransformBounds(new Rect(0, 0, candidate.ActualWidth, candidate.ActualHeight)).Contains(point)));
        };
        handle.PointerReleased += (_, args) =>
        {
            if (pointer != args.Pointer.PointerId) return;
            var index = target is null ? -1 : cards.IndexOf(target);
            Reset();
            handle.ReleasePointerCapture(args.Pointer);
            move(card, index);
            args.Handled = true;
        };
        handle.PointerCaptureLost += (_, _) => Reset();
    }

    private static string ProviderIcon(string source) => source switch
    {
        "月幕Galgame" => "Ym",
        "VNDB" => "Vn",
        "CnGal" => "Cn",
        "稻荷GAL" => "Inari",
        Metadata.KunSource => "Kun",
        Metadata.SteamSource => "Steam",
        Metadata.TouchGalSource => "TouchGal",
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };
}

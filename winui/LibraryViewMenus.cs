// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private bool recentSortOverridden;
    private LibrarySort SelectedLibrarySort => libraryView == LibraryViewKind.Recent && !recentSortOverridden
        ? LibrarySort.Recent : settings.GameSort;

    private string LibraryHeading => libraryView switch
    {
        LibraryViewKind.Favorites => "收藏",
        LibraryViewKind.Recent => "最近在玩",
        LibraryViewKind.Completed => "已通关",
        _ => "游戏库",
    };

    private void BuildLibraryViewMenus()
    {
        var sortMenu = new MenuFlyout();
        foreach (var (sort, title) in new[]
        {
            (LibrarySort.Recent, "最近在玩"), (LibrarySort.Added, "添加时间"),
            (LibrarySort.Name, "名称"), (LibrarySort.Publisher, "发行厂家"),
        })
        {
            var item = new RadioMenuFlyoutItem { Text = title, GroupName = "LibrarySort", FontFamily = Typeface };
            sortMenu.Opening += (_, _) => item.IsChecked = SelectedLibrarySort == sort;
            item.Click += async (_, _) => await Execute(() =>
            {
                settings = Settings.Update(latest => latest with { GameSort = sort });
                recentSortOverridden = libraryView == LibraryViewKind.Recent;
                AutomationProperties.SetItemStatus(librarySortButton, title);
                RefreshCards();
                ScrollTo(0);
                return Task.CompletedTask;
            });
            sortMenu.Items.Add(item);
        }
        librarySortButton.Flyout = sortMenu;
        var viewMenu = new MenuFlyout();
        foreach (var (view, title) in new[]
        {
            (LibraryViewKind.All, "全部游戏"), (LibraryViewKind.Favorites, "收藏"),
            (LibraryViewKind.Recent, "最近在玩"), (LibraryViewKind.Completed, "已通关"),
        })
        {
            var item = new RadioMenuFlyoutItem { Text = title, GroupName = "LibraryView", FontFamily = Typeface };
            viewMenu.Opening += (_, _) => item.IsChecked = libraryView == view;
            item.Click += (_, _) =>
            {
                libraryView = view;
                recentSortOverridden = false;
                sectionHeading.Text = LibraryHeading;
                AutomationProperties.SetItemStatus(libraryViewButton, title);
                RefreshCards();
                ScrollTo(0);
            };
            viewMenu.Items.Add(item);
        }
        libraryViewButton.Flyout = viewMenu;
    }

    private void AddGameMarks(MenuFlyout menu, Game game)
    {
        var favorite = new MenuFlyoutItem { FontFamily = Typeface };
        var completed = new MenuFlyoutItem { FontFamily = Typeface };
        menu.Opening += (_, _) =>
        {
            var entry = settings.EntryFor(game.Folder);
            favorite.Text = entry?.Favorite == true ? "取消收藏" : "加入收藏";
            completed.Text = entry?.Completed == true ? "取消已通关" : "标记为已通关";
        };
        Task Toggle(LibraryViewKind mark)
        {
            settings = Settings.Update(latest => latest.ToggleGameMark(game.Folder, mark));
            RefreshCards();
            return Task.CompletedTask;
        }
        favorite.Click += async (_, _) => await Execute(() => Toggle(LibraryViewKind.Favorites));
        completed.Click += async (_, _) => await Execute(() => Toggle(LibraryViewKind.Completed));
        menu.Items.Add(favorite);
        menu.Items.Add(completed);
        menu.Items.Add(new MenuFlyoutSeparator());
    }
}

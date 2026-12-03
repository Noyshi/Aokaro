// Copyright (c) 2026 Noyshi

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private LibrarySort SelectedLibrarySort => libraryView == LibraryViewKind.Recent
        ? LibrarySort.Recent
        : settings.GameSort == LibrarySort.Recent ? LibrarySort.Name : settings.GameSort;

    private string LibraryHeading => libraryView switch
    {
        LibraryViewKind.Favorites => "收藏",
        LibraryViewKind.Recent => "最近在玩",
        LibraryViewKind.Completed => "已通关",
        _ => "游戏库",
    };

    private static string SortTitle(LibrarySort sort) => sort switch
    {
        LibrarySort.Recent => "最近在玩",
        LibrarySort.Added => "添加时间",
        LibrarySort.Publisher => "发行厂商",
        _ => "名称",
    };

    private void UpdateLibrarySortButton()
    {
        var recent = libraryView == LibraryViewKind.Recent;
        librarySortButton.Visibility = recent ? Visibility.Collapsed : Visibility.Visible;
        librarySortButton.Content = "排序 · " + SortTitle(SelectedLibrarySort);
        AutomationProperties.SetItemStatus(librarySortButton, recent ? "最近在玩" : SortTitle(SelectedLibrarySort));
    }

    private void BuildLibraryViewMenus()
    {
        var sortMenu = new MenuFlyout();
        foreach (var (sort, title) in new[]
        {
            (LibrarySort.Added, "添加时间"), (LibrarySort.Name, "名称"),
            (LibrarySort.Publisher, "发行厂商"),
        })
        {
            var item = new RadioMenuFlyoutItem { Text = title, GroupName = "LibrarySort", FontFamily = Typeface };
            sortMenu.Opening += (_, _) => item.IsChecked = SelectedLibrarySort == sort;
            item.Click += async (_, _) => await Execute(() =>
            {
                settings = Settings.Update(latest => latest with { GameSort = sort });
                UpdateLibrarySortButton();
                RefreshCards();
                ScrollTo(0);
                return Task.CompletedTask;
            });
            sortMenu.Items.Add(item);
        }
        librarySortButton.Flyout = sortMenu;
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
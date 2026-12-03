// Copyright (c) 2026 Noyshi

using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private async Task CheckForUpdates()
    {
        var enabled = typeof(MainWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(attribute => attribute.Key == "AokaroUpdatesEnabled" && attribute.Value == "true");
        if (!enabled)
        {
            Notify("尚未配置更新源。", InfoBarSeverity.Informational);
            return;
        }

        var installDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        using var installed = Registry.CurrentUser.OpenSubKey(@"Software\Aokaro");
        var updater = Path.Combine(installDirectory, "uninstall.exe");
        if (!string.Equals(installed?.GetValue("InstallDirectory") as string, installDirectory, StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(updater))
        {
            Notify("请通过 Aokaro 安装包装好软件后再检查更新。", InfoBarSeverity.Informational);
            return;
        }

        var check = new ProcessStartInfo(updater) { WorkingDirectory = installDirectory, CreateNoWindow = true, UseShellExecute = false };
        check.ArgumentList.Add("/check-update");
        using var process = Process.Start(check) ?? throw new IOException("无法启动更新检查。");
        await process.WaitForExitAsync();
        switch (process.ExitCode)
        {
            case 0:
                Notify("当前已是最新版本。", InfoBarSeverity.Success);
                return;
            case 18: // FluentSetup reports that a newer version is available.
                break;
            default:
                throw new IOException($"检查更新失败（{process.ExitCode}）。请稍后重试。");
        }

        var confirm = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "有可用更新",
            Content = Label("现在下载并安装新版 Aokaro？更新完成后会重新打开软件。", 14),
            PrimaryButtonText = "下载并安装", CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        var install = new ProcessStartInfo(updater) { WorkingDirectory = installDirectory, UseShellExecute = true };
        install.ArgumentList.Add("/install-update");
        install.ArgumentList.Add("/passive");
        install.ArgumentList.Add("/relaunch");
        using var started = Process.Start(install) ?? throw new IOException("无法启动更新安装。");
    }
}

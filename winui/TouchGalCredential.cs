// Copyright (c) 2026 Noyshi

using System.Net;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace Aokaro;

internal sealed partial class MainWindow
{
    private static string TouchGalCredentialPath => Path.Combine(Settings.DataDirectory, "UserData", "TouchGal.credential");

    private static async Task LoadTouchGalCredential()
    {
        try
        {
            var file = new FileInfo(TouchGalCredentialPath);
            if (!file.Exists || file.Length is <= 0 or > 8192 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            var encrypted = CryptographicBuffer.CreateFromByteArray(await File.ReadAllBytesAsync(file.FullName));
            var decrypted = await new DataProtectionProvider().UnprotectAsync(encrypted);
            var token = CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, decrypted);
            if (Metadata.ValidTouchGalToken(token)) Metadata.SetTouchGalToken(token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException or ArgumentException) { }
    }

    private async Task ConfigureTouchGal()
    {
        var input = new PasswordBox { Header = "API Token", PlaceholderText = "tgal_live_…", MaxLength = 512 };
        var dialog = new ContentDialog
        {
            XamlRoot = layout.XamlRoot, FontFamily = Typeface, Title = "配置 TouchGal",
            Content = Group(Label("输入开发者门户生成的 API Token。凭据加密保存在本机。", 14), input),
            PrimaryButtonText = "验证并保存", CloseButtonText = "取消", IsPrimaryButtonEnabled = false,
        };
        input.PasswordChanged += (_, _) => dialog.IsPrimaryButtonEnabled = Metadata.ValidTouchGalToken(input.Password.Trim());
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var token = input.Password.Trim();
        input.Password = "";
        try
        {
            await Metadata.VerifyTouchGalToken(token, metadataLifetime.Token);
            var clear = CryptographicBuffer.ConvertStringToBinary(token, BinaryStringEncoding.Utf8);
            var encrypted = await new DataProtectionProvider("LOCAL=user").ProtectAsync(clear);
            CryptographicBuffer.CopyToByteArray(encrypted, out var bytes);
            var path = TouchGalCredentialPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, bytes, metadataLifetime.Token);
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
            Metadata.SetTouchGalToken(token);
            settings = Settings.Update(latest => latest with
            {
                EnabledMetadataSources = latest.EnabledMetadataSources?.Append(Metadata.TouchGalSource).Distinct().ToArray(),
            });
            Render();
            Notify("TouchGal Token 已验证。", InfoBarSeverity.Success);
            _ = FetchNewMetadata();
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Unauthorized)
        { Notify("TouchGal 拒绝了此 Token，请检查或重新生成。", InfoBarSeverity.Error); }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.TooManyRequests)
        { Notify("TouchGal 请求过于频繁，请稍后再试。", InfoBarSeverity.Warning); }
        catch (OperationCanceledException) when (!closing)
        { Notify("TouchGal 验证超时，请重试。", InfoBarSeverity.Error); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or
            COMException or System.Text.Json.JsonException)
        { Notify("TouchGal 验证或保存失败，请检查网络与应用数据目录。", InfoBarSeverity.Error); }
    }

    private Task RemoveTouchGalCredential()
    {
        File.Delete(TouchGalCredentialPath);
        Metadata.SetTouchGalToken(null);
        activeMetadataJob?.Cancel();
        Render();
        return Task.CompletedTask;
    }
}

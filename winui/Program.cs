// Copyright (c) 2026 Noyshi

using Microsoft.Windows.AppLifecycle;
using System.Runtime.InteropServices;

namespace Aokaro;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var instance = AppInstance.FindOrRegisterForKey("Aokaro.Desktop");
        if (instance.IsCurrent)
        {
            XamlGeneratedProgram.XamlGeneratedMain();
            return;
        }

        AllowSetForegroundWindow(instance.ProcessId);
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        Task.Run(async () => await instance.RedirectActivationToAsync(activation)).GetAwaiter().GetResult();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}

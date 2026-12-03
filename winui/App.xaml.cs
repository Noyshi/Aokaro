// Copyright (c) 2026 Noyshi

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using System.Runtime.InteropServices;

namespace Aokaro;

public partial class App : Application
{
    private Window? window;

    public App()
    {
        InitializeComponent();
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        AppInstance.GetCurrent().Activated += (_, _) => dispatcher.TryEnqueue(ActivateWindow);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window ??= new MainWindow();
        ActivateWindow();
    }

    private void ActivateWindow()
    {
        if (window is null) return;
        if (window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        window.Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window));
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint handle);
}


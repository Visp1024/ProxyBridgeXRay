using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ProxyBridge.GUI.ViewModels;

namespace ProxyBridge.GUI.Views;

public partial class XRayTunnelsWindow : Window
{
    public XRayTunnelsWindow()
    {
        InitializeComponent();
        this.Opened += (_, _) =>
        {
            if (DataContext is XRayTunnelsViewModel vm) vm.Owner = this;
        };
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is XRayTunnelsViewModel vm && vm.HasSelection && vm.EditCommand.CanExecute(null))
            vm.EditCommand.Execute(null);
    }

    private async void OnBrowseXRayPath(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not XRayTunnelsViewModel vm) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select xray executable",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Executable") { Patterns = new[] { "xray.exe", "xray" } },
                new FilePickerFileType("All files") { Patterns = new[] { "*" } },
            }
        });

        if (files.Count > 0)
            vm.XRayPath = files[0].Path.LocalPath;
    }
}

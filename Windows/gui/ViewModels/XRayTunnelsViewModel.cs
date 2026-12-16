using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Controls;
using ProxyBridge.GUI.Common;
using ProxyBridge.GUI.Services;
using ProxyBridge.GUI.Views;

namespace ProxyBridge.GUI.ViewModels;

/// <summary>The "XRay connections" window: list of tunnels with per-row start/stop.</summary>
public class XRayTunnelsViewModel : ViewModelBase
{
    private readonly MainWindowViewModel _main;
    private XRayTunnelItem? _selectedTunnel;
    private string _importUrl = "";
    private string _importMessage = "";
    private bool _importSuccess;

    public Loc Loc => Loc.Instance;

    /// <summary>Owner for child dialogs; set by the window.</summary>
    public Window? Owner { get; set; }

    public ObservableCollection<XRayTunnelItem> Tunnels => _main.XRayTunnels;

    public XRayTunnelItem? SelectedTunnel
    {
        get => _selectedTunnel;
        set
        {
            if (!SetProperty(ref _selectedTunnel, value)) return;
            OnPropertyChanged(nameof(HasSelection));
        }
    }

    public bool HasSelection => _selectedTunnel != null;
    public bool IsEmpty => Tunnels.Count == 0;

    public string XRayPath
    {
        get => _main.XRayPath;
        set { _main.XRayPath = value; OnPropertyChanged(); }
    }

    public string ImportUrl
    {
        get => _importUrl;
        set { SetProperty(ref _importUrl, value); ImportMessage = ""; }
    }

    public string ImportMessage
    {
        get => _importMessage;
        private set
        {
            if (!SetProperty(ref _importMessage, value)) return;
            OnPropertyChanged(nameof(ShowImportSuccess));
            OnPropertyChanged(nameof(ShowImportError));
        }
    }

    public bool ShowImportSuccess => _importSuccess && !string.IsNullOrEmpty(_importMessage);
    public bool ShowImportError => !_importSuccess && !string.IsNullOrEmpty(_importMessage);

    public ICommand AddCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand DuplicateCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand ToggleRunCommand { get; }

    /// <summary>Delete flow (defaults to the confirmation dialog).</summary>
    public Func<XRayTunnelItem, Task>? DeleteHandler { get; set; }

    public XRayTunnelsViewModel(MainWindowViewModel main)
    {
        _main = main;
        Tunnels.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));

        AddCommand = new RelayCommand(async () =>
        {
            var (socks, http) = _main.NextFreeTunnelPorts();
            await OpenEditorAsync(new XRayTunnelConfig { LocalPort = socks, HttpPort = http });
        });

        EditCommand = new RelayCommand(async () =>
        {
            if (_selectedTunnel != null) await OpenEditorAsync(_selectedTunnel.Config.Clone());
        });

        DuplicateCommand = new RelayCommand(() =>
        {
            if (_selectedTunnel == null) return;
            var copy = _selectedTunnel.Config.Clone();
            copy.Id = Guid.NewGuid().ToString("N");
            copy.Name = $"{copy.Name} {Loc.TunnelCopySuffix}";
            (copy.LocalPort, copy.HttpPort) = _main.NextFreeTunnelPorts();
            _main.SaveTunnel(copy);
            SelectedTunnel = FindItem(copy.Id);
        });

        DeleteCommand = new RelayCommand(async () =>
        {
            if (_selectedTunnel != null && DeleteHandler != null) await DeleteHandler(_selectedTunnel);
        });

        ToggleRunCommand = new RelayCommandWithParameter<XRayTunnelItem>(async item =>
        {
            if (item == null) return;
            if (item.IsRunning) _main.StopTunnel(item.Id);
            else await _main.StartTunnelAsync(item.Id);
        });

        ImportCommand = new RelayCommand(Import);
        DeleteHandler = ConfirmAndDeleteAsync;
    }

    // Asks what to do with rules that still use the tunnel (any profile), then deletes it.
    private async Task ConfirmAndDeleteAsync(XRayTunnelItem item)
    {
        if (Owner == null) return;
        var window = new XRayTunnelDeleteWindow();
        window.DataContext = new XRayTunnelDeleteViewModel(
            item.Name,
            _main.RulesReferencingTunnel(item.Id),
            Tunnels.Where(t => t.Id != item.Id).ToList(),
            onConfirm: (action, redirectId) =>
            {
                window.Close();
                _main.DeleteTunnel(item.Id, action, redirectId);
                SelectedTunnel = null;
            },
            onCancel: () => window.Close());
        await window.ShowDialog(Owner);
    }

    private XRayTunnelItem? FindItem(string id)
    {
        foreach (var t in Tunnels) if (t.Id == id) return t;
        return null;
    }

    // Creates a new tunnel straight from a vless:// link: parsing and validation
    // reuse the editor's view model so both paths accept exactly the same links.
    private void Import()
    {
        var url = ImportUrl.Trim();
        var (socks, http) = _main.NextFreeTunnelPorts();
        XRayTunnelConfig? saved = null;
        var editor = new XRaySettingsViewModel(
            new XRayTunnelConfig { LocalPort = socks, HttpPort = http },
            _main.ValidateTunnelPorts,
            onSave: c => saved = c,
            onCancel: () => { });

        editor.ImportUrl = url;
        editor.ImportFromUrlCommand.Execute(null);
        if (!editor.ImportSuccess)
        {
            _importSuccess = false;
            ImportMessage = editor.ImportMessage;
            return;
        }

        editor.SaveCommand.Execute(null);
        if (saved == null)
        {
            _importSuccess = false;
            ImportMessage = $"✗ {Loc.TunnelImportIncomplete}";
            return;
        }

        _main.SaveTunnel(saved);
        SelectedTunnel = FindItem(saved.Id);
        _importSuccess = true;
        _importUrl = "";
        OnPropertyChanged(nameof(ImportUrl));
        ImportMessage = string.Format(Loc.TunnelImported, saved.Name);
    }

    private async Task OpenEditorAsync(XRayTunnelConfig cfg)
    {
        if (Owner == null) return;
        var window = new XRaySettingsWindow();
        window.DataContext = new XRaySettingsViewModel(
            cfg,
            _main.ValidateTunnelPorts,
            onSave: c =>
            {
                _main.SaveTunnel(c);
                SelectedTunnel = FindItem(c.Id);
                window.Close();
            },
            onCancel: () => window.Close());
        await window.ShowDialog(Owner);
    }
}

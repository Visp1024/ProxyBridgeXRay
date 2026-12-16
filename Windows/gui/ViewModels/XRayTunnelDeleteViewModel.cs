using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using ProxyBridge.GUI.Common;
using ProxyBridge.GUI.Services;

namespace ProxyBridge.GUI.ViewModels;

/// <summary>
/// Confirms deleting a tunnel. When rules (in any profile) still use it, asks
/// whether to block them, send them direct or redirect them to another tunnel.
/// </summary>
public class XRayTunnelDeleteViewModel : ViewModelBase
{
    private readonly Action<TunnelDeleteAction, string?> _onConfirm;
    private bool _isBlock = true;
    private bool _isDirect;
    private bool _isRedirect;
    private XRayTunnelItem? _selectedRedirect;

    public Loc Loc => Loc.Instance;

    public bool HasRefs { get; }
    public bool HasNoRefs => !HasRefs;
    public string Headline { get; }
    public IReadOnlyList<string> RefLines { get; }
    public IReadOnlyList<XRayTunnelItem> RedirectTargets { get; }
    public bool CanRedirect => RedirectTargets.Count > 0;

    public bool IsBlock
    {
        get => _isBlock;
        set => SetProperty(ref _isBlock, value);
    }

    public bool IsDirect
    {
        get => _isDirect;
        set => SetProperty(ref _isDirect, value);
    }

    public bool IsRedirect
    {
        get => _isRedirect;
        set => SetProperty(ref _isRedirect, value);
    }

    public XRayTunnelItem? SelectedRedirect
    {
        get => _selectedRedirect;
        set
        {
            if (SetProperty(ref _selectedRedirect, value) && value != null)
            {
                IsBlock = IsDirect = false;
                IsRedirect = true;
            }
        }
    }

    public ICommand ConfirmCommand { get; }
    public ICommand CancelCommand { get; }

    public XRayTunnelDeleteViewModel(
        string tunnelName,
        IReadOnlyList<(string Profile, int Rules)> refs,
        IReadOnlyList<XRayTunnelItem> redirectTargets,
        Action<TunnelDeleteAction, string?> onConfirm,
        Action onCancel)
    {
        _onConfirm = onConfirm;
        HasRefs = refs.Count > 0;
        RedirectTargets = redirectTargets;
        _selectedRedirect = redirectTargets.FirstOrDefault();
        Headline = HasRefs
            ? string.Format(Loc.DeleteTunnelRefs, tunnelName, refs.Sum(r => r.Rules))
            : string.Format(Loc.DeleteTunnelConfirm, tunnelName);
        RefLines = refs.Select(r => string.Format(Loc.DeleteTunnelRefLine, r.Profile, r.Rules)).ToList();

        ConfirmCommand = new RelayCommand(() =>
        {
            if (!HasRefs) { _onConfirm(TunnelDeleteAction.Block, null); return; }   // nothing to re-point
            if (IsRedirect && _selectedRedirect != null) _onConfirm(TunnelDeleteAction.Redirect, _selectedRedirect.Id);
            else if (IsDirect) _onConfirm(TunnelDeleteAction.Direct, null);
            else _onConfirm(TunnelDeleteAction.Block, null);
        });
        CancelCommand = new RelayCommand(onCancel);
    }
}

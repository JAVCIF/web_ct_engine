using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WebCTEngine.Core;
using WebCTEngine.Core.Config;
using WebCTEngine.Core.Launch;

namespace WebCTEngine.App;

// Parte de MainWindow: Send (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ================================================================== enviar entre pestañas

    /// <summary>Una ruta seleccionada en cualquier pestaña (tabla, escáner, variables).</summary>
    private sealed record Sel(GamePath Path, string Label, string PathText);

    private readonly Dictionary<string, Sel> _cmpFocus = new();
    private readonly Dictionary<string, ReadResult> _focusNow = new();
    private DiffResult? _lastDiff;

    private string PathKey(GamePath p) => _s?.PathKey(p) ?? GamePath.Normalize(p.Json);

    private IEnumerable<GamePath> WatchExtra =>
        (_game?.WatchPaths ?? []).Select(j => GamePath.TryCreate(j, out var g) ? g : (GamePath?)null)
                                 .Where(g => g is not null).Select(g => g!.Value);

    private List<Sel> SelectedPaths(DataGrid grid) => grid.SelectedItems.Cast<object>().Select(o => o switch
    {
        ResultRow r => new Sel(r.Path, r.Label, r.PathText),
        VarRowVm v => new Sel(v.Path, v.Label, PathToText(v.Path.Json)),
        CheatRow { IsValue: true } c => new Sel(c.Path, c.Description, c.PathText),
        _ => null
    }).Where(x => x is not null).Select(x => x!).ToList();

    private void SendToTable(List<Sel> sel)
    {
        foreach (var x in sel) AddCheat(x.Path, x.Label, x.PathText);
    }

    private async Task SendToMonitorAsync(List<Sel> sel)
    {
        EnsureTableOwner();
        var list = _game!.WatchPaths;
        var known = new HashSet<string>(list.Select(j => GamePath.TryCreate(j, out var g) ? PathKey(g) : j));
        int added = 0;
        foreach (var x in sel)
            if (known.Add(PathKey(x.Path))) { list.Add(x.Path.Json); added++; }
        if (!_gameIsTemp) SaveCfg();
        await PushWatchPathsAsync();
        // Vigilar implica grabar
        if (_s is { IsConnected: true } s && WatchOn.IsChecked != true)
        {
            WatchOn.IsChecked = true;
            try { await s.SetWatchAsync(true); } catch { }
        }
        UpdateSendInfo();
        Status(Loc.F("S.Msg.SentToMonitor", added));
    }

    private void SendToCompare(List<Sel> sel)
    {
        foreach (var x in sel) _cmpFocus[PathKey(x.Path)] = x;
        CmpOnlySent.IsChecked = true;
        UpdateSendInfo();
        RenderCmp();
        Status(Loc.F("S.Msg.SentToCompare", sel.Count));
    }

    private void UpdateSendInfo()
    {
        int w = _game?.WatchPaths.Count ?? 0;
        WatchInfo.Text = w > 0 ? Loc.F("S.Mon.WatchInfo", w) : "";
        BtnClearWatch.Visibility = w > 0 ? Visibility.Visible : Visibility.Collapsed;
        CmpSentInfo.Text = _cmpFocus.Count > 0 ? Loc.F("S.Cmp.SentInfo", _cmpFocus.Count) : "";
        BtnCmpClearSent.Visibility = _cmpFocus.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void BtnClearWatch_Click(object sender, RoutedEventArgs e)
    {
        if (_game is null) return;
        _game.WatchPaths.Clear();
        if (!_gameIsTemp) SaveCfg();
        await PushWatchPathsAsync();
        UpdateSendInfo();
        _logView?.Refresh();
    }

    /// <summary>Opciones para enviar lo seleccionado a la tabla, al Monitor o al Comparador.</summary>
    private void AddSendItems(ContextMenu menu, List<Sel> sel, bool toTable)
    {
        void Item(string key, Action act)
        {
            var mi = new MenuItem { Header = Loc.T(key), IsEnabled = sel.Count > 0 };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
        }
        if (toTable) Item("S.Send.Table", () => SendToTable(sel));
        Item("S.Send.Monitor", () => _ = SendToMonitorAsync(sel));
        Item("S.Send.Compare", () => SendToCompare(sel));
    }

    // Escáner y Variables: clic derecho (con varias filas seleccionadas se envían todas)
    private void SendGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        var menu = grid.ContextMenu ?? new ContextMenu();
        menu.Items.Clear();
        AddSendItems(menu, SelectedPaths(grid), toTable: true);
        grid.ContextMenu = menu;
    }

    // Variables: doble clic en el número o el nombre → a la tabla (en «Valor» sigue editando)
    private void VarsGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (VarsGrid.CurrentColumn is { IsReadOnly: true } && VarsGrid.SelectedItem is VarRowVm v)
            AddCheat(v.Path, v.Label, PathToText(v.Path.Json));
    }


    private void BtnAddCmp_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in CmpGrid.SelectedItems.OfType<DiffRowVm>().ToList()) AddCheat(r.Path, r.Label, r.PathText);
    }

    private void CmpGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CmpGrid.SelectedItem is DiffRowVm r) AddCheat(r.Path, r.Label, r.PathText);
    }
}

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

// Parte de MainWindow: Compare (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ================================================================== comparar A/B

    private async void BtnSnapA_Click(object sender, RoutedEventArgs e)
    {
        if (!CheckConnected()) return;
        CmpStatus.Text = Loc.T("S.Scan.Busy");
        try
        {
            var snap = await _s!.SnapshotAsync("A", SnapProgress());
            _cmp.Clear();
            _lastDiff = null;
            CmpStatus.Text = Loc.F("S.Cmp.SnapADone", snap.Count);
        }
        catch (Exception ex) { CmpStatus.Text = ex.Message; }
    }

    private async void BtnSnapB_Click(object sender, RoutedEventArgs e)
    {
        if (!CheckConnected()) return;
        CmpStatus.Text = Loc.T("S.Scan.Busy");
        try
        {
            await _s!.SnapshotAsync("B", SnapProgress());
            var d = await _s.DiffAsync(_cmpFocus.Count > 0 ? 200_000 : 5000);
            if (d.Missing == "A") { CmpStatus.Text = Loc.T("S.Cmp.NeedA"); return; }
            _lastDiff = d;
            // Las enviadas que no cambiaron no salen en el diff: su valor (igual en A y B) se lee ahora
            _focusNow.Clear();
            if (_cmpFocus.Count > 0)
            {
                var keys = _cmpFocus.Keys.ToList();
                var rr = await _s.ReadAsync(keys.Select(k => _cmpFocus[k].Path).ToList());
                for (int i = 0; i < keys.Count && i < rr.Count; i++) _focusNow[keys[i]] = rr[i];
            }
            RenderCmp();
        }
        catch (Exception ex) { CmpStatus.Text = ex.Message; }
    }

    private void CmpFilter_Changed(object sender, TextChangedEventArgs e) => _cmpView?.Refresh();

    private static string Show(System.Text.Json.JsonElement v) =>
        v.ValueKind is System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined ? "—" : Loc.Fmt(v);

    /// <summary>Pinta el último A/B: todo lo que cambió, o solo las rutas enviadas (cambien o no).</summary>
    private void RenderCmp()
    {
        _cmp.Clear();
        if (_lastDiff is not { } d) return;
        if (CmpOnlySent.IsChecked == true && _cmpFocus.Count > 0)
        {
            var changed = new Dictionary<string, DiffRow>();
            foreach (var r in d.Rows) changed.TryAdd(PathKey(r.Path), r);
            var rows = new List<DiffRowVm>();
            foreach (var (k, f) in _cmpFocus)
            {
                if (changed.TryGetValue(k, out var r))
                    rows.Add(new DiffRowVm { Path = f.Path, PathText = f.PathText, Label = f.Label, A = Show(r.A), B = Show(r.B), Mark = "≠" });
                else
                {
                    string v = _focusNow.TryGetValue(k, out var now) && now.Exists ? Loc.Fmt(now.Value) : "—";
                    rows.Add(new DiffRowVm { Path = f.Path, PathText = f.PathText, Label = f.Label, A = v, B = v, Mark = "=" });
                }
            }
            foreach (var r in rows.OrderBy(x => x.Mark == "=")) _cmp.Add(r);
            CmpStatus.Text = Loc.F("S.Cmp.SentDone", rows.Count(x => x.Mark == "≠"), rows.Count);
            return;
        }
        foreach (var r in d.Rows)
            _cmp.Add(new DiffRowVm
            {
                Path = r.Path, PathText = r.PathText,
                Label = string.IsNullOrEmpty(r.Label) ? r.PathText : r.Label,
                A = Show(r.A), B = Show(r.B)
            });
        CmpStatus.Text = Loc.F("S.Cmp.Done", d.Total) + (d.Total > d.Rows.Count ? "  " + Loc.F("S.Scan.Showing", d.Rows.Count) : "");
    }

    private void CmpOnlySent_Click(object sender, RoutedEventArgs e) => RenderCmp();

    // La foto se toma por partes: el juego sigue corriendo y aquí se ve el avance
    private IProgress<ScanProgress> SnapProgress() =>
        new Progress<ScanProgress>(p => CmpStatus.Text = Loc.F("S.Cmp.Progress", p.Scanned));

    private void BtnCmpClearSent_Click(object sender, RoutedEventArgs e)
    {
        _cmpFocus.Clear();
        CmpOnlySent.IsChecked = false;
        UpdateSendInfo();
        RenderCmp();
    }
}

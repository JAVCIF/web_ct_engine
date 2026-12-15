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

// Parte de MainWindow: Scanner (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ================================================================== escáner

    private ScanArgs CurrentScanArgs() => new()
    {
        Type = SelType,
        Mode = SelMode,
        Scope = (ScanScopeBox.SelectedItem as Opt<ScanScope>)?.Value ?? Core.ScanScope.Game,
        Value = ScanValue.Text.Trim(),
        Value2 = ScanValue2.Text.Trim(),
        Rounded = ScanRounded.IsChecked == true
    };

    private bool CheckConnected()
    {
        if (_s is { IsConnected: true }) return true;
        Status(Loc.T("S.Msg.NotConnected"));
        return false;
    }

    private async Task RunScanAsync(bool first)
    {
        if (!CheckConnected()) return;
        var a = CurrentScanArgs();
        if (ScanValue.IsEnabled && a.Value.Length == 0) { ScanStatus.Text = Loc.T("S.Scan.NeedValue"); return; }

        BtnFirstScan.IsEnabled = BtnNextScan.IsEnabled = BtnResetScan.IsEnabled = false;
        ScanStatus.Text = Loc.T("S.Scan.Busy");
        try
        {
            // Escaneo por partes: el juego sigue corriendo y aquí se ve el avance
            var prog = new Progress<ScanProgress>(p => ScanStatus.Text = p.Total is int tot
                ? Loc.F("S.Scan.ProgressNext", p.Scanned, tot, p.Found)
                : Loc.F("S.Scan.Progress", p.Scanned, p.Found));
            var sum = first ? await _s!.FirstScanAsync(a, prog) : await _s!.NextScanAsync(a, prog);
            if (first) { _scanActive = true; BuildModes(); }
            await LoadResultsAsync();
            ScanStatus.Text = Loc.F("S.Scan.Done", sum.Count, sum.Ms) +
                              (sum.Truncated ? "  " + Loc.T("S.Scan.Truncated") : "") +
                              (sum.Count > MaxResultRows ? "  " + Loc.F("S.Scan.Showing", MaxResultRows) : "");
        }
        catch (ScanValueException sv) { ScanStatus.Text = Loc.F("S.Scan.BadValue", sv.Field); }
        catch (Exception ex) { ScanStatus.Text = ex.Message; }
        finally
        {
            BtnFirstScan.IsEnabled = true;
            BtnNextScan.IsEnabled = BtnResetScan.IsEnabled = _scanActive;
        }
    }

    private async Task LoadResultsAsync()
    {
        var page = await _s!.ResultsAsync(0, MaxResultRows);
        _results.Clear();
        foreach (var r in page.Rows)
            _results.Add(new ResultRow
            {
                Path = r.Path,
                Label = string.IsNullOrEmpty(r.Label) ? r.PathText : r.Label,
                PathText = r.PathText,
                Previous = Loc.Fmt(r.Previous),
                Value = Loc.Fmt(r.Value)
            });
    }

    private async void BtnFirstScan_Click(object sender, RoutedEventArgs e) => await RunScanAsync(true);
    private async void BtnNextScan_Click(object sender, RoutedEventArgs e) => await RunScanAsync(false);

    private async void BtnResetScan_Click(object sender, RoutedEventArgs e)
    {
        if (_s is not null) { try { await _s.ResetScanAsync(); } catch { } }
        _scanActive = false;
        _results.Clear();
        ScanStatus.Text = "";
        BtnNextScan.IsEnabled = BtnResetScan.IsEnabled = false;
        BuildModes();
    }

    private async void ScanValue_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        await RunScanAsync(!_scanActive);
    }

    private void BtnAddResults_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in ResultsGrid.SelectedItems.OfType<ResultRow>().ToList()) AddCheat(r.Path, r.Label, r.PathText);
    }

    private void ResultsGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is ResultRow r) AddCheat(r.Path, r.Label, r.PathText);
    }
}

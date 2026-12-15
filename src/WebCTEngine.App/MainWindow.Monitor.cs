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

// Parte de MainWindow: Monitor (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ================================================================== monitor

    private async void WatchOn_Click(object sender, RoutedEventArgs e)
    {
        if (!CheckConnected()) { WatchOn.IsChecked = false; return; }
        await _s!.SetWatchAsync(WatchOn.IsChecked == true);
    }

    private async void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        _log.Clear(); _logByK.Clear();
        if (_s is not null) { try { await _s.ClearLogAsync(); } catch { } }
    }

    private bool LogFilterPredicate(object o)
    {
        if (o is not LogRow r) return false;
        if (OnlyBlocked.IsChecked == true && !r.Blocked) return false;
        if (OnlyWatched.IsChecked == true && !WatchedKeys().Contains(PathKey(r.Path))) return false;
        string f = LogFilter.Text.Trim();
        return f.Length == 0 || r.Label.Contains(f, StringComparison.OrdinalIgnoreCase) ||
               r.PathText.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Source.Contains(f, StringComparison.OrdinalIgnoreCase);
    }

    private void LogFilter_Changed(object sender, RoutedEventArgs e) { _watchedKeys = null; _logView?.Refresh(); }

    // Rutas vigiladas = las de la tabla + las enviadas al Monitor
    private HashSet<string>? _watchedKeys;
    private HashSet<string> WatchedKeys() =>
        _watchedKeys ??= new HashSet<string>(ValueRows.Select(c => c.Path).Concat(WatchExtra).Select(PathKey));

    private void BtnAddLog_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in LogGrid.SelectedItems.OfType<LogRow>().ToList()) AddCheat(r.Path, r.Label, r.PathText);
    }

    private void MergeLog(List<LogEntry> entries)
    {
        foreach (var e in entries)
        {
            _logSeq = Math.Max(_logSeq, e.N);
            string time = e.Time.ToString("HH:mm:ss");
            if (_logByK.TryGetValue(e.K, out var row))
            {
                row.New = Loc.Fmt(e.Val);
                row.Count = e.Count;
                row.TimeText = time;
                continue;
            }
            row = new LogRow
            {
                K = e.K, Path = e.Path, PathText = e.PathText,
                Label = string.IsNullOrEmpty(e.Label) ? e.PathText : e.Label,
                Old = Loc.Fmt(e.Old), Source = e.Source, Blocked = e.Blocked
            };
            row.New = Loc.Fmt(e.Val);
            row.Count = e.Count;
            row.TimeText = time;
            _logByK[e.K] = row;
            _log.Insert(0, row);
        }
        while (_log.Count > MaxLogRows)
        {
            var last = _log[^1];
            _logByK.Remove(last.K);
            _log.RemoveAt(_log.Count - 1);
        }
    }
}

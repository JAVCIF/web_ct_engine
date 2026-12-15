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

// Parte de MainWindow: Settings (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ================================================================== ajustes

    private void Settings_LostFocus(object sender, RoutedEventArgs e)
    {
        _cfg.LeProcPath = LePath.Text.Trim();
        _cfg.DeepLKey = DeepLKeyBox.Text.Trim();
        if (int.TryParse(BasePort.Text, out int p) && p is > 1024 and < 65000) _cfg.BasePort = p;
        else BasePort.Text = _cfg.BasePort.ToString();
        if (int.TryParse(RefreshMs.Text, out int ms) && ms is >= 150 and <= 5000)
        {
            _cfg.RefreshMs = ms;
            _timer.Interval = TimeSpan.FromMilliseconds(ms);
        }
        else RefreshMs.Text = _cfg.RefreshMs.ToString();
        SaveCfg();
    }

    private void BtnDetectLe_Click(object sender, RoutedEventArgs e)
    {
        var p = ConfigStore.FindLeProc();
        if (p is null) { Status(Loc.T("S.Msg.LeNotFound")); return; }
        LePath.Text = p;
        Settings_LostFocus(sender, e);
    }

    private void BtnBrowseLe_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "LEProc.exe|LEProc.exe|*.exe|*.exe" };
        if (d.ShowDialog(this) != true) return;
        LePath.Text = d.FileName;
        Settings_LostFocus(sender, e);
    }

    private void BtnRestore_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } r) { Status(Loc.T("S.Msg.SelectGame")); return; }
        try
        {
            bool done = GameLauncher.RestoreOriginal(r.ExePath);
            Status(!done ? Loc.T("S.Msg.NotPatched")
                 : RgssBridge.LastRemoveDeferred ? Loc.T("S.Msg.RestoredDeferred")
                 : Loc.T("S.Msg.Restored"));
        }
        catch (Exception ex) { Status(ex.Message); }
    }
}

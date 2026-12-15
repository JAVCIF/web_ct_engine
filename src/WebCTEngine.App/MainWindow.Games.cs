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

// Parte de MainWindow: Games (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ================================================================== juegos

    private GameRow NewGameRow(GameEntry g)
    {
        var r = new GameRow(g);
        r.Changed += _ => SaveCfg();
        return r;
    }

    private GameRow? SelectedGame => GamesGrid.SelectedItem as GameRow;

    private static string? ExeInFolder(string dir)
    {
        foreach (var n in new[] { "Game.exe", "nw.exe", "game.exe" })
            if (File.Exists(Path.Combine(dir, n))) return Path.Combine(dir, n);
        var skip = new[] { "notification_helper", "crashpad", "unins", "setup", "config", "uninstall", "-32" };
        return Directory.EnumerateFiles(dir, "*.exe")
                   .FirstOrDefault(f => !skip.Any(s => Path.GetFileName(f).Contains(s, StringComparison.OrdinalIgnoreCase)))
               ?? Directory.EnumerateFiles(dir, "*.html").FirstOrDefault();
    }

    private GameEntry? AddGame(string path, bool quiet = false)
    {
        if (Directory.Exists(path)) path = ExeInFolder(path) ?? "";
        bool okExt = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                     path.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
        if (!File.Exists(path) || !okExt)
        {
            Status(Loc.T("S.Msg.NoExe"));
            return null;
        }
        var existing = _games.FirstOrDefault(r => string.Equals(r.ExePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) { GamesGrid.SelectedItem = existing; return existing.Entry; }

        var det = GameDetector.Detect(path);
        if (!det.Supported && !quiet)
        {
            var msg = det.LooksPacked ? Loc.T("S.Msg.Packed") : Loc.T("S.Msg.UnknownEngine");
            if (MessageBox.Show(this, msg, "Web CT Engine", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return null;
        }
        var g = new GameEntry { Name = det.Title, ExePath = Path.GetFullPath(path), Kind = det.KindText };
        _cfg.Games.Add(g);
        var row = NewGameRow(g);
        _games.Insert(0, row);
        GamesGrid.SelectedItem = row;
        SaveCfg();
        Status(Loc.F("S.Msg.Added", g.Name, g.Kind));
        return g;
    }

    private void BtnAddGame_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = Loc.T("S.Dlg.ExeFilter"), Title = Loc.T("S.Games.Add") };
        if (d.ShowDialog(this) == true) AddGame(d.FileName);
    }

    private void GamesGrid_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void GamesGrid_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            foreach (var f in files) AddGame(f);
    }

    private void GamesGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.InvokeAsync(SaveCfg, DispatcherPriority.Background);

    private async void GamesGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<DataGridCell>(d) is { Column.IsReadOnly: false }) return;
        if (SelectedGame is { } r) await LaunchGameAsync(r.Entry);
    }

    private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is { } r) await LaunchGameAsync(r.Entry);
        else Status(Loc.T("S.Msg.SelectGame"));
    }

    private async Task LaunchGameAsync(GameEntry g)
    {
        if (!File.Exists(g.ExePath)) { Status(Loc.T("S.Msg.NoExe")); return; }

        var running = GameLauncher.RunningInstances(g.ExePath);
        if (running.Count > 0)
        {
            // ¿Ya está abierto con conexión (acceso directo / modo compatibilidad)?
            var open = await GameLauncher.ScanOpenGamesAsync(_cfg.BasePort, 30);
            int? port = await FindPortOfGameAsync(open, g);
            if (port is not null)
            {
                foreach (var p in running) p.Dispose();
                await ConnectAsync(port.Value, g);
                return;
            }
            var ans = MessageBox.Show(this, Loc.F("S.Msg.RunningNoPort", g.Name), "Web CT Engine",
                                      MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) { foreach (var p in running) p.Dispose(); return; }
            Status(Loc.T("S.Msg.Closing"));
            await GameLauncher.CloseAsync(running, TimeSpan.FromSeconds(6));
            await Task.Delay(500);
        }

        Status(Loc.F("S.Msg.Launching", g.Name));
        try
        {
            int port = await GameLauncher.LaunchAsync(g.ExePath, g.UseLocaleEmulator, _cfg.LeProcPath, _cfg.BasePort);
            await ConnectAsync(port, g);
        }
        catch (PortBusyException pb)
        {
            Status(Loc.F("S.Msg.PortBusy", pb.Port));
            MessageBox.Show(this, Loc.F("S.Msg.PortBusy", pb.Port), "Web CT Engine", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (FileNotFoundException fnf) when (fnf.Message == "browser")
        {
            Status(Loc.T("S.Msg.NoBrowser"));
        }
        catch (TimeoutException)
        {
            Status(Loc.T("S.Msg.NoPort"));
            MessageBox.Show(this, Loc.T("S.Msg.NoPortLong"), "Web CT Engine", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            Status(ex.Message);
        }
    }

    private void BtnRemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } r) return;
        if (MessageBox.Show(this, Loc.F("S.Msg.ConfirmRemove", r.Name), "Web CT Engine",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _cfg.Games.Remove(r.Entry);
        _games.Remove(r);
        SaveCfg();
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is { } r && File.Exists(r.ExePath))
            Process.Start("explorer.exe", $"/select,\"{r.ExePath}\"");
    }

    private void BtnShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { } r) { Status(Loc.T("S.Msg.SelectGame")); return; }
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string safe = string.Concat(r.Name.Split(Path.GetInvalidFileNameChars()));
            string lnk = Path.Combine(desktop, $"{safe} (Web CT).lnk");
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell");
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = Environment.ProcessPath;
            sc.Arguments = $"--launch {r.Entry.Id}";
            sc.WorkingDirectory = Path.GetDirectoryName(r.ExePath);
            sc.IconLocation = r.ExePath + ",0";
            sc.Description = "Web CT Engine — " + r.Name;
            sc.Save();
            Status(Loc.F("S.Msg.ShortcutDone", lnk));
        }
        catch (Exception ex) { Status(ex.Message); }
    }
}

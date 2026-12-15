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

// Parte de MainWindow: TableFiles (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ---------------------------------------------------------------- archivos .wcte

    private void BtnSaveTable_Click(object sender, RoutedEventArgs e)
    {
        if (Table.Count == 0) { Status(Loc.T("S.Msg.TableEmpty")); return; }
        var d = new SaveFileDialog
        {
            Filter = Loc.T("S.Dlg.WcteFilter"),
            FileName = string.Concat((_game?.Name ?? "tabla").Split(Path.GetInvalidFileNameChars())) + TableFile.Extension
        };
        if (d.ShowDialog(this) != true) return;
        try
        {
            new TableFile
            {
                Game = new TableGameInfo { Name = _game?.Name ?? "", ExePath = _gameIsTemp ? "" : _game?.ExePath ?? "", Kind = _game?.Kind ?? "" },
                Entries = Table,
                Names = _game?.VarNames
            }.Save(d.FileName);
            Status(Loc.F("S.Msg.Exported", d.FileName));
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    private async void BtnOpenTable_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = Loc.T("S.Dlg.WcteOpenFilter") };
        if (d.ShowDialog(this) == true) await OpenTableFileAsync(d.FileName);
    }

    /// <summary>Importar = combinar las entradas de otro archivo con la tabla actual.</summary>
    private void BtnImportTable_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = Loc.T("S.Dlg.WcteOpenFilter") };
        if (d.ShowDialog(this) != true) return;
        try
        {
            var f = TableFile.Load(d.FileName);
            if (!ConfirmScripts(f)) return;
            EnsureTableOwner();
            foreach (var (k, v) in f.Names ?? []) _game!.VarNames.TryAdd(k, v);
            int n = 0;
            foreach (var c in f.Entries)
            {
                if (c.IsValue && _game!.Table.Any(x => x.IsValue && x.PathJson == c.PathJson)) continue;
                _game!.Table.Add(c);
                n++;
            }
            RebuildCheatRows();
            SaveTable();
            Status(Loc.F("S.Msg.Imported", n) + (f.InvalidSkipped > 0 ? "  " + Loc.F("S.Msg.ImportSkipped", f.InvalidSkipped) : ""));
        }
        catch (Exception ex) { Status(ex.Message); }
    }

    /// <summary>Aviso cuando un archivo trae scripts: son código que corre dentro del juego.</summary>
    private bool ConfirmScripts(TableFile f)
    {
        if (f.ScriptCount == 0) return true;
        return MessageBox.Show(this, Loc.F("S.Msg.FileHasScripts", f.ScriptCount), "Web CT Engine",
                               MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
    }

    /// <summary>
    /// Abre un .wcte: busca el juego para el que se hizo, ofrece reconfigurarlo si la ruta
    /// ya no existe, carga la tabla (todo apagado) y ofrece abrir el juego.
    /// </summary>
    private async Task OpenTableFileAsync(string path)
    {
        TableFile f;
        try { f = TableFile.Load(path); }
        catch (Exception ex) { MessageBox.Show(this, Loc.F("S.Msg.BadTableFile", ex.Message), "Web CT Engine"); return; }
        if (!ConfirmScripts(f)) return;

        string gameName = string.IsNullOrWhiteSpace(f.Game.Name) ? Path.GetFileNameWithoutExtension(path) : f.Game.Name;
        GameEntry? g = null;
        bool exists = !string.IsNullOrEmpty(f.Game.ExePath) && File.Exists(f.Game.ExePath);

        if (exists)
        {
            g = _cfg.Games.FirstOrDefault(x => SamePath(x.ExePath, f.Game.ExePath));
            if (g is null)
            {
                // La ruta viene de un archivo ajeno: solo se agrega sin preguntar si es un juego compatible
                var det = GameDetector.Detect(f.Game.ExePath);
                if (det.Supported ||
                    MessageBox.Show(this, Loc.F("S.Msg.WcteUnknownExe", f.Game.ExePath), "Web CT Engine",
                                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                    g = AddGame(f.Game.ExePath, quiet: true);
            }
        }
        else
        {
            var byName = _cfg.Games.FirstOrDefault(x => string.Equals(x.Name, gameName, StringComparison.OrdinalIgnoreCase));
            if (byName is not null && File.Exists(byName.ExePath) &&
                MessageBox.Show(this, Loc.F("S.Msg.UseKnownGame", gameName, byName.ExePath), "Web CT Engine",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                g = byName;
            else
            {
                string msg = byName is not null ? Loc.F("S.Msg.ReconfigureGame", gameName, f.Game.ExePath)
                                                : Loc.F("S.Msg.ConfigureGame", gameName, string.IsNullOrEmpty(f.Game.ExePath) ? "—" : f.Game.ExePath);
                if (MessageBox.Show(this, msg, "Web CT Engine", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    var d = new OpenFileDialog { Filter = Loc.T("S.Dlg.ExeFilter"), Title = gameName };
                    if (d.ShowDialog(this) == true)
                    {
                        if (byName is not null)
                        {
                            byName.ExePath = Path.GetFullPath(d.FileName);           // reconfigurar el que ya estaba
                            byName.Kind = GameDetector.Detect(d.FileName).KindText;
                            _games.FirstOrDefault(r => r.Entry == byName)?.Touch();
                            GamesGrid.Items.Refresh();
                            g = byName;
                        }
                        else g = AddGame(d.FileName, quiet: true);
                    }
                }
            }
        }

        if (g is not null)
        {
            if (g.Table.Count > 0)
            {
                var ans = MessageBox.Show(this, Loc.F("S.Msg.ReplaceTable", g.Name, g.Table.Count), "Web CT Engine",
                                          MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (ans == MessageBoxResult.Cancel) return;
                if (ans == MessageBoxResult.Yes)
                {
                    // Reemplazar: si es el juego conectado, primero se apagan los trucos que estén activos
                    if (_s is { IsConnected: true } && _game == g) await DeactivateEntriesAsync(g.Table.ToList());
                    g.Table.Clear();
                }
            }
            foreach (var c in f.Entries)
                if (!(c.IsValue && g.Table.Any(x => x.IsValue && x.PathJson == c.PathJson))) g.Table.Add(c);
            foreach (var (k, v) in f.Names ?? []) g.VarNames.TryAdd(k, v);
            SaveCfg();
            GamesGrid.SelectedItem = _games.FirstOrDefault(r => r.Entry == g);

            bool connected = _s is { IsConnected: true };
            bool connectedToIt = connected && _game == g;
            if (connectedToIt) { RebuildCheatRows(); await PushWatchPathsAsync(); }
            else
            {
                // La tabla de B nunca se muestra mientras la sesión sigue conectada a A:
                // sus filas actuarían sobre el juego equivocado.
                if (connected)
                {
                    string cur = _game?.Name ?? _s!.Info.Title;
                    if (MessageBox.Show(this, Loc.F("S.Msg.SwitchTableConnected", cur, g.Name), "Web CT Engine",
                                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    {
                        Status(Loc.F("S.Msg.TableSavedFor", Path.GetFileName(path), g.Name, cur));
                        return;
                    }
                    await DisconnectAsync(false);
                }
                _game = g; _gameIsTemp = false;
                RebuildCheatRows();
            }
            Nav.SelectedIndex = PageTable;
            UpdateConnUi();
            Status(Loc.F("S.Msg.TableOpened", Path.GetFileName(path), g.Name, f.Entries.Count));

            if (!connectedToIt && MessageBox.Show(this, Loc.F("S.Msg.LaunchNow", g.Name, g.ExePath, string.IsNullOrEmpty(g.Kind) ? "?" : g.Kind), "Web CT Engine",
                                                  MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                await LaunchGameAsync(g);
        }
        else
        {
            // Sin juego: la tabla queda temporal (se puede guardar como .wcte o asociar después).
            // Si hay un juego conectado, solo se mezcla con su tabla si el usuario lo confirma.
            if (_s is { IsConnected: true })
            {
                string cur = _game?.Name ?? _s.Info.Title;
                if (MessageBox.Show(this, Loc.F("S.Msg.AddTableToConnected", Path.GetFileName(path), cur), "Web CT Engine",
                                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                EnsureTableOwner();
            }
            else { _game = new GameEntry { Name = gameName }; _gameIsTemp = true; }
            foreach (var c in f.Entries) _game!.Table.Add(c);
            foreach (var (k, v) in f.Names ?? []) _game!.VarNames.TryAdd(k, v);
            RebuildCheatRows();
            Nav.SelectedIndex = PageTable;
            UpdateConnUi();
            Status(Loc.F("S.Msg.TableOpenedTemp", Path.GetFileName(path), f.Entries.Count));
        }
    }

    /// <summary>Otra instancia (p. ej. doble clic en un .wcte) le pasa el archivo a esta y se cierra:
    /// así nunca hay dos ventanas guardando config.json a la vez.</summary>
    public async Task HandleExternalOpenAsync(string? path)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false;   // traerla al frente
        if (!string.IsNullOrEmpty(path) && path.EndsWith(TableFile.Extension, StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            await OpenTableFileAsync(path);
    }

    // ---------------------------------------------------------------- asociación .wcte

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    private void BtnAssociate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("exe");
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.wcte")) k.SetValue("", "WebCTEngine.Table");
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\WebCTEngine.Table")) k.SetValue("", Loc.T("S.Set.WcteType"));
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\WebCTEngine.Table\DefaultIcon")) k.SetValue("", $"\"{exe}\",0");
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\WebCTEngine.Table\shell\open\command")) k.SetValue("", $"\"{exe}\" \"%1\"");
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            Status(Loc.T("S.Msg.Associated"));
        }
        catch (Exception ex) { Status(ex.Message); }
    }
}

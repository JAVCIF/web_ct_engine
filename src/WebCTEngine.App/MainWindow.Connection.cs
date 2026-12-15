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

// Parte de MainWindow: Connection (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ================================================================== conexión

    private void UpdateConnUi()
    {
        bool on = _s is { IsConnected: true };
        ConnDot.Fill = on ? new SolidColorBrush(Color.FromRgb(0x4C, 0xD9, 0x64)) : new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77));
        BtnDisconnect.IsEnabled = on;
        if (!on)
        {
            ConnTitle.Text = Loc.T("S.Conn.None");
            ConnSub.Text = Loc.T("S.Conn.NoneSub");
            return;
        }
        var i = _s!.Info;
        ConnTitle.Text = string.IsNullOrWhiteSpace(i.Title) ? (_game?.Name ?? "?") : i.Title;
        ConnSub.Text = $"{i.Engine} · {Loc.T("S.Conn.Port")} {_s.Port}" +
                       (i.IsRpgMaker && !i.InGame ? " · " + Loc.T("S.Conn.TitleScreen") : "") +
                       (_gameIsTemp ? " · " + Loc.T("S.Conn.TempTable") : "");
    }

    private bool _reconnectRefused;

    /// <summary>¿Es el mismo juego? Por .exe (NW.js/Electron), carpeta (Ren'Py/RGSS), archivo (HTML) o título.</summary>
    private static bool SameGameAs(GameInfo a, GameInfo b)
    {
        if (!string.IsNullOrEmpty(a.Exe) && !string.IsNullOrEmpty(b.Exe)) return SamePath(a.Exe, b.Exe);
        if (!string.IsNullOrEmpty(a.Dir) && !string.IsNullOrEmpty(b.Dir)) return SamePath(a.Dir, b.Dir);
        static string Page(string u) => u.Split('#', '?')[0];
        if (a.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && b.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return string.Equals(Page(a.Url), Page(b.Url), StringComparison.OrdinalIgnoreCase);
        return a.Title == b.Title;
    }

    private async Task ConnectAsync(int port, GameEntry? entry, bool reconnect = false, GameInfo? previous = null)
    {
        if (!reconnect) await DisconnectAsync(false);
        Status(Loc.F(reconnect ? "S.Msg.Reconnecting" : "S.Msg.Connecting", port));
        try
        {
            _s = await GameSession.ConnectAsync(port, CurrentLang);
        }
        catch (Exception ex)
        {
            _s = null;
            Status(Loc.F("S.Msg.ConnectFail", port, ex.Message));
            UpdateConnUi();
            return;
        }

        var session = _s;
        session.Disconnected += () => Dispatcher.InvokeAsync(async () => { if (_s == session) await OnLostAsync(session); });
        // El juego recargó (F5): el agente se reinyecta; volver a aplicar los scripts activos
        session.Reinjected += () => Dispatcher.InvokeAsync(async () =>
        {
            if (_s != session) return;
            // Agente nuevo: su monitor arranca apagado y su registro vuelve a contar desde 0
            _logSeq = 0; _logByK.Clear();
            if (WatchOn.IsChecked == true) await session.SetWatchAsync(true);
            await PushWatchPathsAsync();
            await ReapplyTableAsync(session, scripts: true);
            Status(Loc.T("S.Msg.Reapplied"));
        });

        if (reconnect)
        {
            // El puerto solo sirve para encontrar la conexión: antes de tocar nada, comprobar que es el mismo juego
            if (previous is not null && !SameGameAs(previous, session.Info))
            {
                _s = null;
                _reconnectRefused = true;
                try { await session.DisposeAsync(); } catch { }
                UpdateConnUi();
                Status(Loc.F("S.Msg.ReconnectOther", session.Info.Title, port, previous.Title));
                return;
            }
            // Mismo proceso/página: el agente sigue vivo (scripts aplicados). Si el juego se reinició
            // o la página se recargó, el agente es nuevo: se reaplica todo y el registro empieza de cero.
            bool sameInstance = previous is not null && !string.IsNullOrEmpty(previous.Instance) &&
                                previous.Instance == session.Info.Instance;
            if (!sameInstance) { _logSeq = 0; _logByK.Clear(); }
            await ReapplyTableAsync(session, scripts: !sameInstance);
            if (WatchOn.IsChecked == true) await session.SetWatchAsync(true);
            await PushWatchPathsAsync();
            UpdateConnUi();
            Status(Loc.T("S.Msg.Reconnected"));
            return;
        }

        // ¿El juego conectado es de verdad el que se pidió? (por la ruta del .exe si el juego la expone)
        string? exe = session.Info.Exe;
        if (entry is not null && !string.IsNullOrEmpty(exe) && !SamePath(entry.ExePath, exe))
        {
            Status(Loc.F("S.Msg.OtherGame", session.Info.Title, entry.Name));
            entry = null;
        }
        _game = entry ?? MatchGame(session.Info);
        _gameIsTemp = _game is null;
        _game ??= new GameEntry { Name = session.Info.Title };
        if (!_gameIsTemp)
        {
            _game.LastPlayed = DateTime.Now;
            _games.FirstOrDefault(r => r.Entry == _game)?.Touch();
            SaveCfg();
        }

        LoadCheatTable();
        await ReapplyTableAsync(session, scripts: true);
        BuildConsoleTemplates();

        _scanActive = false;
        _results.Clear();
        BtnNextScan.IsEnabled = BtnResetScan.IsEnabled = false;
        ScanStatus.Text = "";
        BuildModes();

        _log.Clear(); _logByK.Clear(); _logSeq = 0;
        _tick = 0;
        if (WatchOn.IsChecked == true) await session.SetWatchAsync(true);

        await PushWatchPathsAsync();
        _actors.Clear(); _inv.Clear(); _cmp.Clear(); CmpStatus.Text = "";
        BuildVarKinds();
        await ReloadVarsAsync();
        UpdateConnUi();
        Status(Loc.F("S.Msg.Connected", session.Info.Title, session.Info.Engine));
    }

    private GameEntry? MatchGame(GameInfo info)
    {
        if (!string.IsNullOrEmpty(info.Exe))
            return _cfg.Games.FirstOrDefault(g => SamePath(g.ExePath, info.Exe));   // con exe: solo por ruta
        return _cfg.Games.FirstOrDefault(g => string.Equals(g.Name, info.Title, StringComparison.OrdinalIgnoreCase));
    }

    private async Task DisconnectAsync(bool message)
    {
        var s = _s;
        _s = null;
        if (s is not null) { try { await s.DisposeAsync(); } catch { } }
        _vars.Clear();
        UpdateConnUi();
        BuildVarKinds();
        if (message) Status(Loc.T("S.Msg.Disconnected"));
    }

    private async Task OnLostAsync(GameSession lost)
    {
        int port = lost.Port;
        var previous = lost.Info;
        _reconnectRefused = false;
        _s = null;
        UpdateConnUi();
        try { await lost.DisposeAsync(); } catch { }

        // Si el juego sigue respondiendo en el puerto, reconectar solo
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            if (_s is not null) return;                       // el usuario ya se conectó a otro
            if (await GameLauncher.ProbeAnyAsync(port) is not null)
            {
                await ConnectAsync(port, _game, reconnect: true, previous: previous);
                if (_s is not null || _reconnectRefused) return;   // reconectado, o el puerto es de otro juego
            }
            await Task.Delay(800 * attempt);
        }
        BuildVarKinds();
        Status(Loc.T("S.Msg.Lost"));
        // El juego se cerró: quitar el puente (Ren'Py/RGSS) o el puerto (NW.js) si está activado
        if (_cfg.AutoRestore && !_gameIsTemp && _game is { } g && File.Exists(g.ExePath))
        {
            string exe = g.ExePath;
            _ = Task.Run(async () => { await Task.Delay(3000); GameLauncher.RestoreIfIdle(exe); });
        }
    }

    private async void BtnDisconnect_Click(object sender, RoutedEventArgs e) => await DisconnectAsync(true);

    /// <summary>Entre los juegos abiertos con depuración, busca el que corresponde a este .exe.</summary>
    private async Task<int?> FindPortOfGameAsync(List<OpenGame> open, GameEntry g)
    {
        foreach (var og in open)
        {
            var id = await GameSession.IdentifyAsync(og.Port);
            if (id is null) continue;
            bool? same = id.SameExe(g.ExePath);
            if (same == true) return og.Port;
            if (same == false) continue;
            // El juego no expone su .exe (p. ej. Electron): confirmar por título
            if (MessageBox.Show(this, Loc.F("S.Msg.ConfirmSameGame", id.Title, og.Port, g.Name), "Web CT Engine",
                                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                return og.Port;
        }
        return null;
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    private async void BtnFindOpen_Click(object sender, RoutedEventArgs e)
    {
        Status(Loc.T("S.Msg.Scanning"));
        var found = await GameLauncher.ScanOpenGamesAsync(_cfg.BasePort, 30);
        OpenGamesList.ItemsSource = found.Select(f => new OpenGameItem(f)).ToList();
        Status(Loc.F("S.Msg.FoundOpen", found.Count));
        if (sender == BtnQuickConnect)
        {
            if (found.Count == 1) await ConnectAsync(found[0].Port, null);
            else Nav.SelectedIndex = 0;
        }
    }

    private async void BtnConnectOpen_Click(object sender, RoutedEventArgs e)
    {
        if (OpenGamesList.SelectedItem is not OpenGameItem it)
        {
            if (OpenGamesList.Items.Count == 1) it = (OpenGameItem)OpenGamesList.Items[0];
            else return;
        }
        await ConnectAsync(it.Game.Port, null);
    }
}

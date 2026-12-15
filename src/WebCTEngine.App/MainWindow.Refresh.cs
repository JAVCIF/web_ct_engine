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

// Parte de MainWindow: Refresh (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ================================================================== refresco periódico

    private async void Timer_Tick(object? sender, EventArgs e)
    {
        if (_busy || _s is not { IsConnected: true } s) return;
        _busy = true;
        try
        {
            int page = _page;
            _tick++;

            // Al principio el juego puede no haber terminado de cargar (p. ej. Tyrano aún sin iniciar):
            // se revisa el motor más seguido durante los primeros segundos.
            if (_tick % 10 == 0 || (_tick < 40 && _tick % 2 == 0))
            {
                bool wasInGame = s.Info.InGame;
                string prevProfile = s.Info.Profile;
                await s.RefreshInfoAsync();
                UpdateConnUi();
                if (prevProfile != s.Info.Profile)
                {
                    BuildVarKinds();
                    BuildConsoleTemplates();
                    await ReloadVarsAsync();
                }
                else if (!wasInGame && s.Info.InGame && page == PageVars) await ReloadVarsAsync();
            }

            // Variables vacías (juego cargando o en el título): reintentar solo
            if (page == PageVars && _vars.Count == 0 && _tick % 4 == 0 && VarKind.SelectedItem is not null)
                await ReloadVarsAsync();

            if (page == PageParty && !_editing)
            {
                await RefreshPartyAsync(false);
            }
            else if (page == PageTable && _cheats.Any(r => r.IsValue) && !_editing)
            {
                await RefreshTableValuesAsync();
            }
            else if (page == PageScanner && _results.Count > 0)
            {
                var rows = _results.Take(300).ToList();
                var rr = await s.ReadAsync(rows.Select(r => r.Path).ToList());
                for (int i = 0; i < rows.Count && i < rr.Count; i++)
                    rows[i].Value = rr[i].Exists ? Loc.Fmt(rr[i].Value) : "?";
            }
            else if (page == PageVars && _vars.Count > 0 && !_editing && !string.IsNullOrEmpty(_varKind))
            {
                var rows = await s.VarsAsync(_varKind);
                // Misma lista de rutas en el mismo orden → actualizar valores; si cambió algo, recargar
                bool sameLayout = rows.Count == _vars.Count;
                for (int i = 0; sameLayout && i < rows.Count; i++)
                    sameLayout = rows[i].PathRaw.GetRawText() == _vars[i].Path.Json;
                if (sameLayout)
                    for (int i = 0; i < rows.Count; i++) _vars[i].Update(Loc.Fmt(rows[i].Value), rows[i].Locked);
                else await ReloadVarsAsync();
            }

            if (page != PageTable && _tick % 2 == 0 && _cheats.Any(r => r.IsValue && r.Entry.Frozen))
            {
                // En otras pestañas también se vigilan los congelados de la tabla (sin redibujar valores)
                await RefreshTableValuesAsync(updateValues: false);
            }

            if (WatchOn.IsChecked == true)
            {
                var entries = await s.LogSinceAsync(_logSeq);
                if (entries.Count > 0) MergeLog(entries);
            }
        }
        catch (Exception ex) { Status(ex.Message); }
        finally { _busy = false; }
    }
}

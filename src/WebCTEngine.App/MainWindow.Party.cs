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

// Parte de MainWindow: Party (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ================================================================== grupo (RPG Maker)

    private async Task RefreshPartyAsync(bool force)
    {
        if (_s is not { IsConnected: true } s) { PartyMsg.Text = Loc.T("S.Msg.NotConnected"); return; }
        if (!s.Info.IsRpgMaker) { PartyMsg.Text = Loc.T("S.Party.NotRm"); _actors.Clear(); _inv.Clear(); return; }
        RmParty? p;
        try { p = await s.RmPartyAsync(); } catch (Exception ex) { PartyMsg.Text = ex.Message; return; }
        if (p is null) { PartyMsg.Text = Loc.T("S.Vars.Empty"); return; }
        PartyMsg.Text = "";
        if (force || !PartyGold.IsKeyboardFocusWithin) PartyGold.Text = p.Gold.ToString();

        // personajes: si cambió quién está en el grupo, reconstruir
        if (_actors.Select(a => a.Id).SequenceEqual(p.Actors.Select(a => a.Id)))
            for (int i = 0; i < p.Actors.Count; i++) _actors[i].Update(p.Actors[i]);
        else
        {
            _actors.Clear();
            foreach (var a in p.Actors)
            {
                var row = new ActorRow { Id = a.Id, Name = a.Name };
                row.Update(a);
                row.Edited += async (r, field, value) => await EditActorAsync(r, field, value);
                _actors.Add(row);
            }
        }

        // inventario: mismo orden → solo cantidades
        bool same = _inv.Count == p.Inv.Count;
        for (int i = 0; same && i < p.Inv.Count; i++) same = _inv[i].Kind == p.Inv[i].Kind && _inv[i].Id == p.Inv[i].Id;
        if (same)
        {
            bool ownedChanged = false;
            for (int i = 0; i < p.Inv.Count; i++)
            {
                bool before = _inv[i].Owned;
                _inv[i].Update(p.Inv[i].Count);
                ownedChanged |= before != _inv[i].Owned;
            }
            if (ownedChanged && InvOwned.IsChecked == true) _invView?.Refresh();
        }
        else
        {
            _inv.Clear();
            foreach (var it in p.Inv)
            {
                var row = new InvRow { Kind = it.Kind, Id = it.Id, Name = it.Name };
                row.Update(it.Count);
                row.Edited += async r => await EditItemAsync(r);
                _inv.Add(row);
            }
        }
    }

    private async Task EditActorAsync(ActorRow r, string field, string value)
    {
        if (!CheckConnected()) return;
        if (!double.TryParse(value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                             System.Globalization.CultureInfo.InvariantCulture, out double v)) { Status(Loc.T("S.Msg.WriteFail")); return; }
        bool ok = await _s!.RmSetActorAsync(r.Id, field, v);
        Status(ok ? Loc.T("S.Msg.Written") : Loc.T("S.Msg.WriteFail"));
        await RefreshPartyAsync(false);
    }

    private async Task EditItemAsync(InvRow r)
    {
        if (!CheckConnected()) return;
        if (!int.TryParse(r.Count, out int n) || n < 0) { Status(Loc.T("S.Msg.WriteFail")); return; }
        int now = await _s!.RmSetItemAsync(r.Kind, r.Id, n);
        Status(Loc.F("S.Msg.ItemSet", r.Name, now));
        r.Update(now);
    }

    private async void BtnSetGold_Click(object sender, RoutedEventArgs e)
    {
        if (!CheckConnected()) return;
        if (!long.TryParse(PartyGold.Text.Trim(), out long g) || g < 0) { Status(Loc.T("S.Msg.WriteFail")); return; }
        long now = await _s!.RmSetGoldAsync(g);
        PartyGold.Text = now.ToString();
        Status(Loc.F("S.Msg.GoldSet", now));
    }

    private void PartyGold_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) BtnSetGold_Click(sender, e);
    }

    private async void BtnPartyRefresh_Click(object sender, RoutedEventArgs e) => await RefreshPartyAsync(true);
    private void InvFilter_Changed(object sender, RoutedEventArgs e) => _invView?.Refresh();
}

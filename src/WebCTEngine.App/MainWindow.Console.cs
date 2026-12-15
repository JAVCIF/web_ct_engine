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

// Parte de MainWindow: Console (ver MainWindow.xaml.cs para los campos y la ventana)
public partial class MainWindow
{
    // ================================================================== consola

    private sealed class TemplateItem(ScriptTemplate t, string lang)
    {
        public ScriptTemplate T { get; } = t;
        public override string ToString() => T.Name(lang);
    }

    /// <summary>Ejemplos según el motor conectado (o todos si no hay juego).</summary>
    private void BuildConsoleTemplates()
    {
        var list = _s is { IsConnected: true }
            ? ScriptTemplates.For(ScriptTemplates.EngineOf(_s.Info))
            : ScriptTemplates.All;
        ConsoleTemplates.ItemsSource = list.Select(t => new TemplateItem(t, CurrentLang)).ToList();
        ConsoleTemplates.SelectedIndex = ConsoleTemplates.Items.Count > 0 ? 0 : -1;
    }

    private void BtnConsoleInsert_Click(object sender, RoutedEventArgs e)
    {
        if (ConsoleTemplates.SelectedItem is not TemplateItem it) return;
        if (string.IsNullOrWhiteSpace(ConsoleInput.Text)) ConsoleInput.Text = it.T.Code;
        else ConsoleInput.SelectedText = it.T.Code;
        ConsoleInput.Focus();
    }

    private async void BtnConsoleSaveScript_Click(object sender, RoutedEventArgs e)
    {
        string name = ConsoleTemplates.SelectedItem is TemplateItem it && ConsoleInput.Text.Trim() == it.T.Code.Trim()
            ? it.T.Name(CurrentLang) : "";
        await NewScriptAsync(name, ConsoleInput.Text);
    }

    private async void BtnRun_Click(object sender, RoutedEventArgs e) => await RunConsoleAsync();

    private async void ConsoleInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            await RunConsoleAsync();
        }
    }

    private async Task RunConsoleAsync()
    {
        if (!CheckConnected()) return;
        string code = ConsoleInput.Text;
        if (string.IsNullOrWhiteSpace(code)) return;
        string res = await _s!.EvalAsync(code);
        ConsoleOutput.AppendText($"> {code.Trim()}\n{res}\n\n");
        ConsoleOutput.ScrollToEnd();
    }
}

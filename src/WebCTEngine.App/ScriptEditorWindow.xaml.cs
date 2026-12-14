using System.Windows;
using System.Windows.Input;
using WebCTEngine.Core;

namespace WebCTEngine.App;

/// <summary>Editor de scripts de la tabla de trucos ([ENABLE]/[DISABLE] o de un solo uso).</summary>
public partial class ScriptEditorWindow : Window
{
    private readonly Func<string, Task<string>>? _run;
    private readonly string _lang;

    public string ScriptName => NameBox.Text.Trim();
    public string Code => CodeBox.Text;

    public ScriptEditorWindow(string name, string code, string engine, string lang, Func<string, Task<string>>? run)
    {
        InitializeComponent();
        _run = run;
        _lang = lang;
        NameBox.Text = name;
        CodeBox.Text = code;
        Templates.ItemsSource = ScriptTemplates.For(engine).Select(t => new TemplateItem(t, lang)).ToList();
        if (Templates.Items.Count > 0) Templates.SelectedIndex = 0;
        BtnTestOn.IsEnabled = BtnTestOff.IsEnabled = run is not null;
        if (run is null) OutputBox.Text = Loc.T("S.Msg.NotConnected");
        Loaded += (_, _) => { (string.IsNullOrEmpty(name) ? NameBox : CodeBox).Focus(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; BtnTestOn_Click(this, e); }
        };
    }

    private sealed class TemplateItem(ScriptTemplate t, string lang)
    {
        public ScriptTemplate T { get; } = t;
        public override string ToString() => T.Name(lang);
    }

    private void BtnInsert_Click(object sender, RoutedEventArgs e)
    {
        if (Templates.SelectedItem is not TemplateItem it) return;
        if (string.IsNullOrWhiteSpace(CodeBox.Text)) CodeBox.Text = it.T.Code;
        else CodeBox.SelectedText = it.T.Code;
        if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = it.T.Name(_lang);
    }

    private async Task TestAsync(bool enable)
    {
        if (_run is null) return;
        var sec = ScriptSections.Parse(CodeBox.Text);
        string code = enable ? sec.Enable : sec.Disable;
        if (string.IsNullOrWhiteSpace(code)) { OutputBox.Text = Loc.T(enable ? "S.Ed.Empty" : "S.Ed.NoDisable"); return; }
        BtnTestOn.IsEnabled = BtnTestOff.IsEnabled = false;
        try
        {
            string r = await _run(code);
            OutputBox.Text = (enable ? "[ENABLE]" : "[DISABLE]") + "\n" + r;
        }
        catch (Exception ex) { OutputBox.Text = "✖ " + ex.Message; }
        finally { BtnTestOn.IsEnabled = BtnTestOff.IsEnabled = true; }
    }

    private async void BtnTestOn_Click(object sender, RoutedEventArgs e) => await TestAsync(true);
    private async void BtnTestOff_Click(object sender, RoutedEventArgs e) => await TestAsync(false);

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(CodeBox.Text)) { OutputBox.Text = Loc.T("S.Ed.Empty"); return; }
        if (string.IsNullOrWhiteSpace(NameBox.Text)) NameBox.Text = Loc.T("S.Ed.Untitled");
        DialogResult = true;
    }
}

using System.Globalization;
using System.Windows;

namespace WebCTEngine.App;

public partial class App : Application
{
    /// <summary>"es" o "en". Cambia el diccionario de textos en caliente.</summary>
    public static void SetLanguage(string lang)
    {
        lang = lang == "en" ? "en" : "es";
        var merged = Current.Resources.MergedDictionaries;
        var old = merged.FirstOrDefault(d => d.Source?.OriginalString.Contains("Strings/") == true);
        var dict = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Strings/{lang}.xaml", UriKind.Absolute) };
        if (old is null) merged.Add(dict);
        else merged[merged.IndexOf(old)] = dict;
    }

    public static string SystemLanguage =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es" ? "es" : "en";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            MessageBox.Show(ex.Exception.Message, "Web CT Engine", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        var w = new MainWindow(e.Args);
        MainWindow = w;
        w.Show();
    }
}

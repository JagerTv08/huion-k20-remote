using System.Reflection;
using System.Windows;

namespace HuionVolume;

public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();
        var assembly = typeof(AboutDialog).Assembly;
        string author = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company;
        BuildLabel.Text = $"Keydial Mini K20 · {assembly.GetName().Version?.ToString(3)}";
        AuthorSignature.Text = author;
    }
}

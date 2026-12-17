using System.Windows;
using Bazaq.Helpers;

namespace Bazaq.UI;

public partial class WildcardHelpDialog : Window
{
    public WildcardHelpDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);
    }
}


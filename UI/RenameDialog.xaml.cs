
using System;
using System.IO;
using System.Windows;
using Bazaq.Helpers;

namespace Bazaq.UI;

public partial class RenameDialog : Window
{
    public string NewName { get; private set; }

    public RenameDialog(string currentName)
    {
        InitializeComponent();
        NewName = currentName;
        NameTextBox.Text = currentName;

        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);

        Loaded += (_, _) =>
        {
            NameTextBox.Focus();
            int dot = currentName.LastIndexOf('.');
            if (dot > 0)
                NameTextBox.Select(0, dot);
            else
                NameTextBox.SelectAll();
        };
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        string trimmed = NameTextBox.Text.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            System.Windows.MessageBox.Show(
                this,
                "השם שהוזן אינו תקין.",
                "שגיאה",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        NewName = trimmed;
        DialogResult = true;
    }
}


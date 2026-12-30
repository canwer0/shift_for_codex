using System.Windows;
using System.Windows.Controls;

namespace Orbit;

partial class ProfileDialog : Window
{
    internal ProfileDialog(Window owner, string title, string action, string? message = null, bool destructive = false)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        Confirm.Content = action;
        Message.Text = message;
        if (destructive)
        {
            Confirm.SetResourceReference(BackgroundProperty, "DangerFill");
            Confirm.SetResourceReference(ForegroundProperty, "DangerInk");
        }
    }

    internal string? EditName(string name)
    {
        Message.Visibility = Visibility.Collapsed;
        Field.Visibility = Visibility.Visible;
        Edit.Text = name;
        Loaded += (_,_) => { Edit.Focus(); Edit.SelectAll(); };
        return ShowDialog() == true ? Edit.Text.Trim() : null;
    }

    void NameChanged(object sender, TextChangedEventArgs e) =>
        Confirm.IsEnabled = !string.IsNullOrWhiteSpace(Edit.Text);

    void ConfirmClick(object sender, RoutedEventArgs e) => DialogResult = true;
}

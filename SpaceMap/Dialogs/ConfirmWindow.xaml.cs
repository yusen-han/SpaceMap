using System.Windows;
using System.Windows.Input;

namespace SpaceMap.Dialogs;

public partial class ConfirmWindow : Window
{
    public ConfirmWindow(string title, string message, string detail, string confirmText = "移到回收站")
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        DetailText.Text = detail;
        ConfirmButton.Content = confirmText;
        Loaded += (_, _) =>
        {
            ConfirmButton.Focus();
            Activate();
        };
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                // 忽略拖拽过程中的异常。
            }
        }
    }
}

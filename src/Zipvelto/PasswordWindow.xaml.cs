using System.Windows;

namespace Zipvelto;

public partial class PasswordWindow : Window
{
    public string Password => PasswordInput.Password;

    public PasswordWindow(bool retry)
    {
        InitializeComponent();
        Hint.Text = retry ? "密码不正确，请重试。" : "请输入密码以继续。";
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => PasswordInput.Focus();

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (Password.Length > 0)
            DialogResult = true;
    }
}

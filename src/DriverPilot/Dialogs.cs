using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using MessageBox = Wpf.Ui.Controls.MessageBox;
using MessageBoxResult = Wpf.Ui.Controls.MessageBoxResult;
using TextBlock = System.Windows.Controls.TextBlock;

namespace DriverPilot
{
    /// <summary>Themed confirm / info dialogs.</summary>
    internal static class Dialogs
    {
        private static TextBlock Body(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 };

        public static async Task<bool> ConfirmAsync(string title, string text, string yes)
        {
            var box = new MessageBox
            {
                Title = title,
                Content = Body(text),
                PrimaryButtonText = yes,
                PrimaryButtonAppearance = ControlAppearance.Primary,
                CloseButtonText = "Cancel",
            };
            return await box.ShowDialogAsync() == MessageBoxResult.Primary;
        }

        public static async Task InfoAsync(string title, string text)
        {
            var box = new MessageBox
            {
                Title = title,
                Content = Body(text),
                IsPrimaryButtonEnabled = false,
                CloseButtonText = "OK",
            };
            await box.ShowDialogAsync();
        }
    }
}

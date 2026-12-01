using System.Windows;
using FontMaker.Models;
using Microsoft.Win32;

namespace FontMaker.Services;

/// <summary>File and message dialogs, kept out of the view model so it stays testable.</summary>
public sealed class DialogService
{
    public string? PickImage() =>
        Open("תמונות|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff", "בחר תמונה");

    public string? PickFontFile() =>
        Open("קבצי פונט|*.ttf;*.otf", "בחר פונט בסיס");

    public string? PickProject() =>
        Open("פרויקט פונט|*.fontproj", "פתח פרויקט");

    public string? SaveProject(string fontName) =>
        Save("פרויקט פונט|*.fontproj", fontName + ".fontproj", "שמור פרויקט");

    public string? SaveExport(string fontName) =>
        Save("BMFont|*.fnt", fontName + ".fnt", "ייצוא פונט");

    public void ShowInfo(string text) =>
        MessageBox.Show(text, "FontMaker", MessageBoxButton.OK, MessageBoxImage.Information);

    public void ShowError(string text) =>
        MessageBox.Show(text, "FontMaker", MessageBoxButton.OK, MessageBoxImage.Warning);

    /// <summary>Shows the letter assignment dialog. Returns false when the user cancels; on success each slot's Character holds the user's input.</summary>
    public bool ConfirmLetters(IReadOnlyList<LetterSlot> slots)
    {
        var window = new LetterAssignWindow(slots) { Owner = Application.Current.MainWindow };
        return window.ShowDialog() == true;
    }

    private static string? Open(string filter, string title)
    {
        var dialog = new OpenFileDialog { Filter = filter, Title = title };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static string? Save(string filter, string fileName, string title)
    {
        var dialog = new SaveFileDialog { Filter = filter, FileName = fileName, Title = title };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

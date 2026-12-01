using System.Windows;
using FontMaker.Models;

namespace FontMaker;

/// <summary>Asks the user which character each detected letter is. Results are written back to <see cref="LetterSlot.Character"/>.</summary>
public partial class LetterAssignWindow : Window
{
    private readonly IReadOnlyList<LetterSlot> _slots;

    public LetterAssignWindow(IReadOnlyList<LetterSlot> slots)
    {
        InitializeComponent();
        _slots = slots;
        LettersList.ItemsSource = slots;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string? error = Validate();
        if (error is not null)
        {
            MessageBox.Show(this, error, "FontMaker", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        DialogResult = true;
    }

    /// <summary>Each letter needs exactly one character, and no character may be used twice.</summary>
    private string? Validate()
    {
        var seen = new HashSet<string>();
        foreach (var slot in _slots)
        {
            string text = slot.Character.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (text.Length != 1)
            {
                return $"באות מספר {slot.Number} יש להזין תו אחד בלבד.";
            }

            if (!seen.Add(text))
            {
                return $"התו '{text}' הוזן ליותר מאות אחת. כל אות צריכה תו משלה.";
            }
        }

        return null;
    }
}

using System.Windows.Media;

namespace FontMaker.Models;

/// <summary>A letter found in an imported sheet. <see cref="Character"/> is what the user typed for it.</summary>
public sealed class LetterSlot(int number, int line, ImageSource preview)
{
    public int Number { get; } = number;

    public int Line { get; } = line;

    public ImageSource Preview { get; } = preview;

    public string Character { get; set; } = "";
}

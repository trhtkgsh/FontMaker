namespace FontMaker.ViewModels;

/// <summary>A character the selected installed font contains.</summary>
public sealed record SourceChar(char Character)
{
    public string Label => Character == ' ' ? "␠" : Character.ToString();

    public int Code => Character;
}

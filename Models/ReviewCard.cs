using System.ComponentModel;
using System.Text.Json.Serialization;
using MajsoulReview.Services;

namespace MajsoulReview.Models;

public sealed class ReviewCard : INotifyPropertyChanged
{
    private string? _question;
    private string? _answer;

    [JsonRequired]
    public Guid Id { get; init; } = Guid.NewGuid();

    // Keep the original JSON keys. Old absolute paths may belong to a different user.
    [JsonInclude, JsonPropertyName("QuestionImagePath")]
    internal string RelativeQuestionPath
    {
        get => ImagePath(_question, "question.jpg");
        private set => _question = value;
    }

    [JsonInclude, JsonPropertyName("AnswerImagePath")]
    internal string RelativeAnswerPath
    {
        get => ImagePath(_answer, "answer.jpg");
        private set => _answer = value;
    }

    [JsonIgnore]
    public string QuestionImagePath => Path.GetFullPath(RelativeQuestionPath, AppPaths.Root);
    [JsonIgnore]
    public string AnswerImagePath => Path.GetFullPath(RelativeAnswerPath, AppPaths.Root);

    public string Category { get; set; } = "牌效";
    public string Tags { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public string SourceWindowTitle { get; set; } = string.Empty;
    public int CorrectCount { get; set; }
    public int WrongCount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    [JsonIgnore]
    public string DisplayTitle => $"{Category}错题";

    [JsonIgnore]
    public string DisplayMeta => $"{CreatedAt:yyyy-MM-dd HH:mm}  {Category}";

    [JsonIgnore]
    public string DisplayStats => $"做对 {CorrectCount}  ·  做错 {WrongCount}";

    public event PropertyChangedEventHandler? PropertyChanged;

    internal ReviewCard Edited(string category, string tags, string note, bool swap)
    {
        var copy = (ReviewCard)MemberwiseClone();
        copy.Category = category;
        copy.Tags = tags;
        copy.Note = note;
        copy.UpdatedAt = DateTime.Now;
        if (swap)
        {
            copy.RelativeQuestionPath = RelativeAnswerPath;
            copy.RelativeAnswerPath = RelativeQuestionPath;
        }
        return copy;
    }

    internal void ApplyEdit(ReviewCard copy)
    {
        Category = copy.Category;
        Tags = copy.Tags;
        Note = copy.Note;
        UpdatedAt = copy.UpdatedAt;
        RelativeQuestionPath = copy.RelativeQuestionPath;
        RelativeAnswerPath = copy.RelativeAnswerPath;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    internal void ApplyReview(int correct, int wrong, DateTime updatedAt)
    {
        CorrectCount = correct;
        WrongCount = wrong;
        UpdatedAt = updatedAt;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayStats)));
    }

    private string ImagePath(string? stored, string fallback)
    {
        // Never follow the directory from a backup, even if it appears to be local.
        var name = Path.GetFileName(stored)?.ToLowerInvariant();
        if (name is not ("question.jpg" or "answer.jpg" or "question.jpeg" or "answer.jpeg" or "question.png" or "answer.png"))
        {
            name = fallback;
        }
        return $"images/{Id:N}/{name}";
    }
}

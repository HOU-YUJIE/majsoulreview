using System.IO.Compression;
using System.Text.Json;
using MajsoulReview.Models;

namespace MajsoulReview.Services;

public sealed class CardRepository
{
    private sealed record ReviewCounts(int CorrectCount, int WrongCount, DateTime UpdatedAt);

    private readonly Dictionary<Guid, ReviewCard> _cards = [];
    private readonly HashSet<Guid> _pendingReviews = [];
    private IReadOnlyList<ReviewCard>? _ordered;

    public CardRepository()
    {
        AppPaths.EnsureCreated();
        foreach (var card in JsonStorage.Load(AppPaths.CardsFile, new List<ReviewCard>()))
        {
            if (card is null || card.Id == Guid.Empty || !_cards.TryAdd(card.Id, card))
            {
                throw new InvalidDataException($"错题 ID 缺失或重复，请检查 {AppPaths.CardsFile}。");
            }
            card.Category ??= "其他";
            card.Tags ??= string.Empty;
            card.Note ??= string.Empty;
        }

        foreach (var path in Directory.EnumerateFiles(AppPaths.Reviews, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) ||
                !_cards.TryGetValue(id, out var card))
            {
                continue;
            }

            var counts = JsonStorage.Load<ReviewCounts?>(path, null);
            // Replaying a snapshot after an interrupted consolidation must be idempotent.
            if (counts is not null &&
                counts.CorrectCount >= card.CorrectCount && counts.WrongCount >= card.WrongCount &&
                (counts.CorrectCount > card.CorrectCount || counts.WrongCount > card.WrongCount))
            {
                card.ApplyReview(counts.CorrectCount, counts.WrongCount, counts.UpdatedAt);
            }
            _pendingReviews.Add(id);
        }

        // Resolve legacy paths in memory. Opening the library must not overwrite the old index.
    }

    public IReadOnlyList<ReviewCard> GetAll() => _ordered ??= _cards.Values
        .OrderByDescending(card => card.CreatedAt)
        .ToList();

    public void AddBatch(IReadOnlyList<(ReviewCard Card, byte[] Question, byte[] Answer)> items)
    {
        if (items.Count == 0) return;

        var ids = new HashSet<Guid>();
        foreach (var (card, question, answer) in items)
        {
            if (card.Id == Guid.Empty || _cards.ContainsKey(card.Id) || !ids.Add(card.Id) ||
                question.Length == 0 || answer.Length == 0)
            {
                throw new InvalidDataException("无法保存，题目 ID 重复、无效或截图为空。");
            }
        }

        var createdFiles = new List<string>();
        var createdDirectories = new List<string>();
        try
        {
            foreach (var (card, question, answer) in items)
            {
                var directory = ImageDirectory(card);
                if (Path.Exists(directory))
                {
                    throw new IOException($"截图目录已存在，未覆盖原文件：{directory}");
                }
                Directory.CreateDirectory(directory);
                createdDirectories.Add(directory);
                WriteImage(card.QuestionImagePath, question);
                WriteImage(card.AnswerImagePath, answer);
            }
            SaveIndex(_cards.Values.Concat(items.Select(item => item.Card)));
        }
        catch
        {
            foreach (var path in createdFiles) AtomicFile.TryDelete(path);
            foreach (var directory in createdDirectories) RemoveEmptyDirectory(directory);
            throw;
        }
        foreach (var item in items) _cards.Add(item.Card.Id, item.Card);
        _ordered = null;

        void WriteImage(string path, byte[] bytes)
        {
            using var stream = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            createdFiles.Add(path);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
    }

    public void Edit(ReviewCard card, string category, string tags, string note, bool swap)
    {
        EnsureCurrent(card);
        var edited = card.Edited(category, tags, note, swap);
        SaveIndex(_cards.Values.Select(item => item.Id == card.Id ? edited : item));
        card.ApplyEdit(edited);
    }

    public void RecordReview(ReviewCard card, bool correct)
    {
        EnsureCurrent(card);
        var counts = new ReviewCounts(
            checked(card.CorrectCount + (correct ? 1 : 0)),
            checked(card.WrongCount + (correct ? 0 : 1)),
            DateTime.Now);
        JsonStorage.Save(ReviewFile(card.Id), counts);
        _pendingReviews.Add(card.Id);
        card.ApplyReview(counts.CorrectCount, counts.WrongCount, counts.UpdatedAt);
    }

    public bool Delete(ReviewCard card)
    {
        EnsureCurrent(card);
        var directory = ImageDirectory(card);
        SaveIndex(_cards.Values.Where(item => item.Id != card.Id));
        _cards.Remove(card.Id);
        _ordered = null;

        var ok = AtomicFile.TryDelete(card.QuestionImagePath);
        ok &= AtomicFile.TryDelete(card.AnswerImagePath);
        RemoveEmptyDirectory(directory);
        return ok;
    }

    public void ExportBackup(string exportPath)
    {
        var target = Path.GetFullPath(exportPath);
        if (!string.Equals(Path.GetExtension(target), ".zip", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(Path.TrimEndingDirectorySeparator(AppPaths.Root) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("请将 ZIP 备份保存到错题集数据目录以外的位置。");
        }

        AtomicFile.Write(target, stream =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            using (var index = archive.CreateEntry("cards.json").Open())
            {
                JsonStorage.Write(index, _cards.Values);
            }
            if (JsonStorage.Load<JsonElement?>(AppPaths.SettingsFile, null) is { } settings)
            {
                using var entry = archive.CreateEntry("settings.json").Open();
                JsonStorage.Write(entry, settings);
            }
            foreach (var card in _cards.Values)
            {
                ImageDirectory(card);
                if (card.RelativeQuestionPath == card.RelativeAnswerPath)
                {
                    throw new InvalidDataException($"题目 {card.Id:N} 的两张截图指向同一文件，请检查题库。");
                }
                AddImage(card.QuestionImagePath, card.RelativeQuestionPath);
                AddImage(card.AnswerImagePath, card.RelativeAnswerPath);
            }

            void AddImage(string source, string entryName)
            {
                var image = new FileInfo(source);
                if (image.Length == 0 || image.LinkTarget is not null)
                {
                    throw new InvalidDataException($"截图为空或指向链接，无法备份：{source}");
                }
                archive.CreateEntryFromFile(source, entryName, CompressionLevel.NoCompression);
            }
        });
    }

    private static string ReviewFile(Guid id) => Path.Combine(AppPaths.Reviews, $"{id:N}.json");

    private static string ImageDirectory(ReviewCard card)
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(card.QuestionImagePath)!);
        if (directory.Parent?.LinkTarget is not null || directory.LinkTarget is not null)
        {
            throw new IOException($"截图目录指向链接，已停止操作：{directory.FullName}");
        }
        return directory.FullName;
    }

    private void SaveIndex(IEnumerable<ReviewCard> cards)
    {
        // An index update also consolidates review counts. Only remove snapshots after commit.
        JsonStorage.Save(AppPaths.CardsFile, cards);
        foreach (var id in _pendingReviews)
        {
            AtomicFile.TryDelete(ReviewFile(id));
        }
        _pendingReviews.Clear();
    }

    private void EnsureCurrent(ReviewCard card)
    {
        if (!_cards.TryGetValue(card.Id, out var current) || !ReferenceEquals(card, current))
        {
            throw new InvalidOperationException("找不到这道错题，请重新选择。");
        }
    }

    private static void RemoveEmptyDirectory(string directory)
    {
        try { Directory.Delete(directory); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

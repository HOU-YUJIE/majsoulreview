using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MajsoulReview.Models;
using MajsoulReview.Services;

internal static class StorageTests
{
    public static void Run()
    {
        var root = Environment.GetEnvironmentVariable("MAJSOULREVIEW_TEST_ROOT");
        if (string.IsNullOrWhiteSpace(root) || Path.GetFullPath(root) != AppPaths.Root || Path.Exists(root))
            throw new InvalidOperationException("Storage tests require an unused, isolated MAJSOULREVIEW_TEST_ROOT.");

        using (AppPaths.AcquireWriteLock())
        {
            Throws<IOException>(() => AppPaths.AcquireWriteLock().Dispose());
        }
        AppPaths.AcquireWriteLock().Dispose();

        AppPaths.EnsureCreated();
        var id = Guid.NewGuid();
        var dir = Directory.CreateDirectory(Path.Combine(AppPaths.Images, id.ToString("N"))).FullName;
        var question = Path.Combine(dir, "question.png");
        var answer = Path.Combine(dir, "answer.jpg");
        File.WriteAllBytes(question, [1, 2]);
        File.WriteAllBytes(answer, [3, 4]);
        JsonStorage.Save(AppPaths.CardsFile, new[] { new
        {
            Id = id,
            QuestionImagePath = $@"C:\Users\Other\AppData\Local\MajsoulReview\images\{id:N}\question.png",
            AnswerImagePath = @"..\..\elsewhere\answer.jpg",
            CorrectCount = 2
        } });
        JsonStorage.Save(AppPaths.SettingsFile, new { Hotkey = "F6" });

        var original = File.ReadAllText(AppPaths.CardsFile);
        var repo = new CardRepository();
        var card = repo.GetAll().Single();
        Check(Path.GetFullPath(card.QuestionImagePath) == question && Path.GetFullPath(card.AnswerImagePath) == answer);
        Check(File.ReadAllText(AppPaths.CardsFile) == original);
        var notified = 0;
        card.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ReviewCard.DisplayStats)) notified++; };
        repo.RecordReview(card, true);
        repo.RecordReview(card, false);
        Check(notified == 2 && card.CorrectCount == 3 && card.WrongCount == 1);
        Check(File.ReadAllText(AppPaths.CardsFile) == original);
        var snapshot = Directory.GetFiles(AppPaths.Reviews).Single();
        using (File.OpenRead(snapshot))
        {
            Throws<UnauthorizedAccessException>(() => repo.RecordReview(card, false));
            Check(card.WrongCount == 1 && notified == 2);
        }

        repo = new CardRepository();
        card = repo.GetAll().Single();
        Check(card.CorrectCount == 3 && card.WrongCount == 1);
        var first = new ReviewCard();
        var second = new ReviewCard();
        using (File.OpenRead(AppPaths.CardsFile))
        {
            Throws<UnauthorizedAccessException>(() => repo.Edit(card, "防守", "", "不能保存", true));
            Throws<UnauthorizedAccessException>(() => repo.Delete(card));
            Throws<UnauthorizedAccessException>(() => repo.AddBatch([(first, [5], [6]), (second, [7], [8])]));
            Check(card.Note == "" && Path.GetFullPath(card.QuestionImagePath) == question);
            Check(repo.GetAll().Count == 1 && Directory.GetDirectories(AppPaths.Images).Single() == dir);
            Check(File.Exists(snapshot) && File.Exists(question) && File.Exists(answer));
        }
        repo.Edit(card, "防守", "立直", "内容", false);
        var migrated = File.ReadAllText(AppPaths.CardsFile);
        Check(migrated.Contains($"images/{id:N}/question.png") && !migrated.Contains("Other"));
        Check(!File.Exists(snapshot) && Path.GetFullPath(card.QuestionImagePath) == question);
        repo.Edit(card, "防守", "立直", "内容", true);
        Check(Path.GetFullPath(card.QuestionImagePath) == answer && Path.GetFullPath(card.AnswerImagePath) == question);
        Check(File.ReadAllBytes(question).SequenceEqual(new byte[] { 1, 2 }));
        Check(File.ReadAllBytes(answer).SequenceEqual(new byte[] { 3, 4 }));

        repo.AddBatch([(first, [5], [6]), (second, [7], [8])]);
        Check(repo.GetAll().Count == 3);
        Throws<InvalidDataException>(() => repo.AddBatch([(first, [1], [2])]));
        Check(repo.Delete(second) && !File.Exists(second.QuestionImagePath));
        repo.RecordReview(card, false);
        File.WriteAllText(Path.Combine(root, "private.tmp"), "excluded");

        var backup = Path.TrimEndingDirectorySeparator(root) + "-" + Guid.NewGuid().ToString("N") + ".zip";
        Throws<InvalidOperationException>(() => repo.ExportBackup(Path.Combine(root, "self.zip")));
        Throws<InvalidOperationException>(() => repo.ExportBackup(backup + ".txt"));
        File.WriteAllText(backup, "old");
        repo.ExportBackup(backup);
        using (var zip = ZipFile.OpenRead(backup))
        {
            Check(zip.Entries.Count == 6 && zip.GetEntry("settings.json") != null);
            Check(zip.GetEntry($"images/{id:N}/question.png") != null);
        }
        var bytes = File.ReadAllBytes(backup);
        File.WriteAllBytes(question, []);
        Throws<InvalidDataException>(() => repo.ExportBackup(backup));
        Check(bytes.SequenceEqual(File.ReadAllBytes(backup)));
        File.Delete(question);
        Throws<IOException>(() => repo.ExportBackup(backup));
        Check(bytes.SequenceEqual(File.ReadAllBytes(backup)));

        // Restore just the ZIP into an empty data directory, without any count snapshots.
        Directory.Move(root, backup + ".old");
        ZipFile.ExtractToDirectory(backup, root);
        File.Delete(backup);
        Directory.Move(backup + ".old", Path.Combine(root, "original"));
        var restored = new CardRepository().GetAll().Single(c => c.Id == id);
        Check(restored.Note == "内容" && restored.CorrectCount == 3 && restored.WrongCount == 2);
        Check(File.ReadAllBytes(restored.QuestionImagePath).First() == 3);
        Check(File.ReadAllBytes(restored.AnswerImagePath).First() == 1);
        Check(JsonStorage.Load<JsonElement>(AppPaths.SettingsFile, default).GetProperty("Hotkey").GetString() == "F6");

        File.WriteAllText(AppPaths.CardsFile, "[");
        Throws<InvalidDataException>(() => new CardRepository());
        Check(File.ReadAllText(AppPaths.CardsFile) == "[");
    }

    private static void Check(bool condition, [CallerLineNumber] int line = 0)
    {
        if (!condition) throw new InvalidOperationException($"Storage check failed at line {line}.");
    }

    private static void Throws<T>(Action action, [CallerLineNumber] int line = 0) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} at line {line}.");
    }
}

using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MajsoulReview;
using MajsoulReview.Models;
using MajsoulReview.Services;
using MajsoulReview.Windows;

internal static class Regression
{
    private sealed class TestApp : App
    {
        // Suppress the real startup handler when testing bindings via Dispatcher.Invoke.
        protected override void OnStartup(StartupEventArgs e) { }
    }

    [STAThread]
    public static void Main()
    {
        var sandbox = Directory.CreateTempSubdirectory("MajsoulReview-tests-");
        var root = Path.Combine(sandbox.FullName, "data");
        Environment.SetEnvironmentVariable("MAJSOULREVIEW_TEST_ROOT", root);
        Check(AppPaths.Root == root);
        try
        {
            StorageTests.Run();
            Console.WriteLine("Storage and backup passed");
            Directory.Move(root, Path.Combine(sandbox.FullName, "storage"));
            var app = new TestApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            UiTests();
            app.Shutdown();
            Console.WriteLine("Offline WPF regression passed");
        }
        finally
        {
            sandbox.Delete(recursive: true);
        }
    }

    private static void UiTests()
    {
        var repo = new CardRepository();
        var empty = new MainWindow();
        Layout(empty, 940, 620);
        Check(empty.EmptyState.Visibility == Visibility.Visible && Equals(empty.EmptyAction.Content, "手动截图"));
        Preview(empty, "empty");
        var now = DateTime.Now;
        var first = new ReviewCard { Note = new string('牌', 400), CreatedAt = now };
        var last = new ReviewCard { Tags = "last", Note = "secret", CreatedAt = now.AddDays(-1) };
        var question = Picture(45);
        var answer = Picture(180);
        repo.AddBatch([(first, question, answer), (last, question, answer)]);

        // No Window.Show, system hotkeys or desktop capture are used by these tests.
        var w = new MainWindow();
        Layout(w, 940, 620);
        Preview(w, "normal");
        Check(w.CardsList.SelectedIndex == 0 && w.CardImage.Source != null && w.CardNote.Text == "");
        var firstRow = (ReviewCard)w.CardsList.SelectedItem;
        Click(w.ExpandButton);
        Click(w.ExpandedRevealButton);
        Layout(w, 940, 620);
        Preview(w, "review");
        Check(w.ExpandedImageView.Visibility == Visibility.Visible && w.CardNote.Text == first.Note);
        Check(w.NoteScroll.ScrollableHeight > 0 && w.ExpandedNoteScroll.ScrollableHeight > 0);
        Click(w.ExpandedCorrectButton);
        Check(firstRow.CorrectCount == 1 && w.CardsList.SelectedIndex == 1);
        Check(w.ExpandedImageView.Visibility == Visibility.Visible && w.ExpandedCardImage.Source == w.CardImage.Source);
        Check(w.CardNote.Text == "" && w.ExpandedReviewActions.Visibility == Visibility.Collapsed);
        Click(w.ExpandedRevealButton);
        Click(w.ExpandedWrongButton);
        Click(w.ExpandedWrongButton);
        Check(((ReviewCard)w.CardsList.SelectedItem).WrongCount == 1 && !w.CorrectButton.IsEnabled);
        Check(w.ExpandedCardReviewStats.Text == w.CardReviewStats.Text);
        w.SearchBox.Text = "牌牌";
        Check(ReferenceEquals(w.CardsList.SelectedItem, firstRow) && w.CardNote.Text == "");
        w.SearchBox.Text = "none";
        Check(w.CardsList.SelectedIndex == -1 && w.ExpandedImageView.Visibility == Visibility.Collapsed);
        Check(w.ExpandedCardImage.Source is null && w.CardImage.Source is null);
        Check(Equals(w.EmptyAction.Content, "清空搜索"));
        Click(w.EmptyAction);
        Check(w.SearchBox.Text.Length == 0 && w.CardsList.SelectedIndex == 0);
        Click(w.ExpandButton);
        File.WriteAllBytes(last.QuestionImagePath, [0, 0, 0]);
        w.CardsList.SelectedIndex = 1;
        Check(w.ImageError.Text != "" && w.ExpandedCardImage.Source == null);
        Click(w.RevealButton);
        Check(w.CardImage.Source != null && !w.CorrectButton.IsEnabled);
        w.CardsList.SelectedIndex = 0;
        File.Delete(first.AnswerImagePath);
        Click(w.RevealButton);
        Check(w.ExpandedCardImage.Source is null && !w.ExpandedWrongButton.IsEnabled && w.ImageError.Text != "");

        var source = ScreenCaptureService.LoadImage(question);
        var crop = new CropWindow(source);
        Layout(crop, 900, 600);
        Check(!crop.ConfirmButton.IsEnabled && crop.SelectedCrop == null);
        var region = new NormalizedCrop(0.25, 0.25, 0.5, 0.5);
        var table = ScreenCaptureService.Crop(source, region);
        var solution = ScreenCaptureService.Crop(ScreenCaptureService.LoadImage(answer), region);
        Check(table.PixelWidth == 160 && table.PixelHeight == 90);
        var editor = new CardEditorWindow(table, solution, ["牌效", "其他"]);
        Layout(editor, 920, 620);
        Check(editor.Question == table && editor.Answer == solution && editor.Category == "牌效");
    }

    private static void Preview(Window window, string name)
    {
        if (!Environment.GetCommandLineArgs().Contains("--preview")) return;
        var root = (FrameworkElement)window.Content;
        var visual = new DrawingVisual();
        var size = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, size);
        }
        var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(Path.Combine(AppContext.BaseDirectory, name + ".png"));
        encoder.Save(stream);
    }

    private static void Layout(Window window, int width, int height)
    {
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void Click(System.Windows.Controls.Primitives.ButtonBase button) =>
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static byte[] Picture(byte color)
    {
        var pixels = new byte[320 * 180 * 3];
        Array.Fill(pixels, color);
        var source = BitmapSource.Create(320, 180, 96, 96, PixelFormats.Bgr24, null, pixels, 320 * 3);
        source.Freeze();
        return ScreenCaptureService.EncodeJpeg(source);
    }

    private static void Check(bool condition, [CallerLineNumber] int line = 0)
    {
        if (!condition) throw new InvalidOperationException($"Regression failed at line {line}.");
    }
}

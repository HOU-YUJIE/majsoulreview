using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MajsoulReview.Models;
using MajsoulReview.Services;
using MajsoulReview.Windows;
using Microsoft.Win32;

namespace MajsoulReview;

public partial class MainWindow : Window
{
    private readonly CardRepository _cards = new();
    private readonly SettingsRepository _settingsRepository = new();
    private readonly HotkeyService _hotkey = new();

    private AppSettings _settings;
    private BitmapSource? _pendingQuestion;
    private NormalizedCrop? _pendingCrop;
    private CaptureTarget? _pendingTarget;
    private bool _exporting;
    private bool _reloading;
    private bool _closed;
    private bool _questionLoaded;
    private bool _hotkeyReady;
    private bool _appActive;
    private bool _captureBusy;
    private bool _showingAnswer;
    private bool _gradedThisView;
    private string _recordedHotkey = "F8";
    private bool _recordedControl;
    private bool _recordedAlt;
    private bool _recordedShift;
    private bool _recordedWindows;
    private bool _hotkeySuspendedForRecording;

    public MainWindow()
    {
        InitializeComponent();
        _settings = _settingsRepository.Load();
        LoadSettingsControls();
        ReloadCards();
        _hotkey.Pressed += (_, _) => HandleCaptureHotkey();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
    }

    private ReviewCard? SelectedCard => CardsList.SelectedItem as ReviewCard;

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        _hotkey.Initialize(new WindowInteropHelper(this).Handle);
        Application.Current.Activated += App_Activated;
        Application.Current.Deactivated += App_Deactivated;
        RegisterCurrentHotkey(showError: true);
    }

    private void App_Activated(object? sender, EventArgs e)
    {
        // Let single-key shortcuts work as normal input in the search box and editor.
        _appActive = true;
        _hotkey.Unregister();
    }

    private void App_Deactivated(object? sender, EventArgs e)
    {
        _appActive = false;
        if (_closed) return;
        if (!RegisterCurrentHotkey(showError: false))
        {
            var hint = $"{_settings.HotkeyDisplay} 已被占用，请回到主窗口更换快捷键。";
            ShowToast("快捷键不可用", hint);
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_exporting)
        {
            e.Cancel = true;
            return;
        }
        _closed = true;
        Application.Current.Activated -= App_Activated;
        Application.Current.Deactivated -= App_Deactivated;
        _hotkey.Dispose();
        StatusToast.DismissAll();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ExpandedImageView.Visibility == Visibility.Visible)
        {
            CloseExpandedImage();
            e.Handled = true;
        }
    }

    private void LoadSettingsControls()
    {
        _recordedHotkey = _settings.Hotkey;
        _recordedControl = _settings.UseControl;
        _recordedAlt = _settings.UseAlt;
        _recordedShift = _settings.UseShift;
        _recordedWindows = _settings.UseWindows;
        HotkeyInput.Text = _settings.HotkeyDisplay;
        UpdateStatus();
    }

    private void HotkeyInput_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _hotkey.Unregister();
        _hotkeySuspendedForRecording = true;
        HotkeyInput.Text = "请按下新的快捷键...";
    }

    private void HotkeyInput_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        HotkeyInput.Text = CreateRecordedSettings().HotkeyDisplay;
        if (_hotkeySuspendedForRecording)
        {
            RegisterCurrentHotkey(showError: false);
            _hotkeySuspendedForRecording = false;
        }
    }

    private void HotkeyInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (IsModifierKey(key))
        {
            HotkeyInput.Text = "继续按下一个主键...";
            return;
        }

        if (key is Key.None or Key.ImeProcessed or Key.DeadCharProcessed)
        {
            return;
        }

        var modifiers = Keyboard.Modifiers;
        _recordedHotkey = key.ToString();
        _recordedControl = modifiers.HasFlag(ModifierKeys.Control);
        _recordedAlt = modifiers.HasFlag(ModifierKeys.Alt);
        _recordedShift = modifiers.HasFlag(ModifierKeys.Shift);
        _recordedWindows = modifiers.HasFlag(ModifierKeys.Windows);

        HotkeyInput.Text = CreateRecordedSettings().HotkeyDisplay;
        TryApplyRecordedHotkey(showSuccess: false);
        Keyboard.ClearFocus();
    }

    private static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin;

    private AppSettings CreateRecordedSettings() => new()
    {
        Hotkey = _recordedHotkey,
        UseControl = _recordedControl,
        UseAlt = _recordedAlt,
        UseShift = _recordedShift,
        UseWindows = _recordedWindows,
        LastCrop = _settings.LastCrop,
        Categories = [.. _settings.Categories]
    };

    private void ApplyHotkey_Click(object sender, RoutedEventArgs e)
    {
        TryApplyRecordedHotkey(showSuccess: true);
    }

    private bool TryApplyRecordedHotkey(bool showSuccess)
    {
        var previous = _settings;
        _settings = CreateRecordedSettings();

        if (!RegisterCurrentHotkey(showError: false))
        {
            _settings = previous;
            LoadSettingsControls();
            RegisterCurrentHotkey(showError: false);
            _hotkeySuspendedForRecording = false;
            MessageBox.Show(
                "该快捷键已被其他程序占用，请换一个组合。",
                "快捷键不可用",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        if (!TrySaveSettings())
        {
            _settings = previous;
            LoadSettingsControls();
            RegisterCurrentHotkey(showError: false);
            _hotkeySuspendedForRecording = false;
            return false;
        }
        _hotkeySuspendedForRecording = false;
        HotkeyInput.Text = _settings.HotkeyDisplay;
        UpdateStatus(showSuccess ? "快捷键设置已保存" : $"快捷键已更新为 {_settings.HotkeyDisplay}");
        return true;
    }

    private bool RegisterCurrentHotkey(bool showError)
    {
        var registered = _hotkeyReady = _hotkey.Register(_settings);
        if (_appActive) _hotkey.Unregister();
        if (!registered && showError)
        {
            MessageBox.Show(
                $"无法注册快捷键 {_settings.HotkeyDisplay}，请在左下角更换组合。",
                "快捷键不可用",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        UpdateStatus();
        return registered;
    }

    private bool CanStart()
    {
        if (_captureBusy || _exporting) return false;
        if (!_hotkeyReady && !RegisterCurrentHotkey(showError: true)) return false;
        if (_pendingQuestion != null && MessageBox.Show(this, "丢弃已暂存的第一张截图并重新开始？",
                "题面尚未保存", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        ResetCaptureSession();
        StatusToast.DismissAll();
        return true;
    }

    private void EmptyAction_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(SearchBox.Text)) SearchBox.Clear();
        else StartCapture_Click(sender, e);
    }

    private void StartCapture_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStart()) return;
        WindowState = WindowState.Minimized;
        ShowToast("准备捕获错误一打", $"切换到雀魂错误一打界面，按 {_settings.HotkeyDisplay}");
    }

    private void ResetCrop_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStart()) return;
        var previous = _settings.LastCrop;
        _settings.LastCrop = null;
        if (!TrySaveSettings())
        {
            _settings.LastCrop = previous;
            return;
        }
        UpdateStatus("截图区域已清除，下次第一张截图时会重新框选");
    }

    private async void HandleCaptureHotkey()
    {
        if (_captureBusy || _exporting || _closed ||
            Application.Current.Windows.OfType<Window>().Any(w => w.IsActive && w is not StatusToast))
            return;

        _captureBusy = true;
        try
        {
            // Bind before yielding to the dispatcher or waiting for the toast to disappear.
            var target = ScreenCaptureService.GetForegroundTarget();
            StatusToast.DismissAll();

            if (_pendingTarget != null && _pendingTarget != target)
                throw new InvalidOperationException("请回到第一张图的复盘窗口，或点击「手动截图」重新开始。");

            await Task.Delay(100);
            if (_closed) return;
            var image = await Task.Run(() => ScreenCaptureService.TryCapture(target));
            if (_closed) return;
            if (image == null || !ScreenCaptureService.IsCurrent(target))
                throw new InvalidOperationException("窗口已切换或移出屏幕，请让原复盘窗口完整可见后重试。");

            if (_pendingQuestion is null) CaptureQuestion(image, target);
            else CaptureAnswer(image);
        }
        catch (Exception ex)
        {
            if (_closed) return;
            ShowToast("截图未完成", ex.Message, seconds: 4);
            UpdateStatus(ex.Message);
        }
        finally { _captureBusy = false; }
    }

    private void CaptureQuestion(BitmapSource image, CaptureTarget target)
    {
        var crop = _settings.LastCrop;
        if (crop is null)
        {
            WindowState = WindowState.Normal;
            Show();
            Activate();
            var cropWindow = new CropWindow(image) { Owner = this };
            if (cropWindow.ShowDialog() != true || cropWindow.SelectedCrop is null)
            {
                UpdateStatus("已取消截图");
                return;
            }
            crop = cropWindow.SelectedCrop;
            _settings.LastCrop = crop;
            TrySaveSettings();
        }
        _pendingCrop = crop;
        _pendingQuestion = ScreenCaptureService.Crop(image, crop);
        _pendingTarget = target;
        WindowState = WindowState.Minimized;
        ShowToast("错误一打已暂存", $"切换到正确一打，再按 {_settings.HotkeyDisplay}");
        UpdateStatus("等待第二张截图 · 正确一打");
    }

    private void CaptureAnswer(BitmapSource image)
    {
        if (_pendingQuestion is null || _pendingCrop is null) return;
        var answer = ScreenCaptureService.Crop(image, _pendingCrop);
        WindowState = WindowState.Normal;
        Show();
        Activate();
        var card = new ReviewCard { SourceWindowTitle = "手动截图" };
        var editor = new CardEditorWindow(_pendingQuestion, answer, _settings.Categories)
        {
            Owner = this,
            SaveCard = view =>
            {
                card.Category = view.Category;
                card.Tags = view.Tags;
                card.Note = view.Note;
                _cards.AddBatch([(card, ScreenCaptureService.EncodeJpeg(view.Question),
                    ScreenCaptureService.EncodeJpeg(view.Answer))]);
            }
        };
        var saved = editor.ShowDialog() == true;
        ResetCaptureSession();
        if (!saved) return;
        SaveCategories(editor.Categories);
        ShowSaved(card.Id, "错题已保存");
    }

    private void ShowSaved(Guid id, string message)
    {
        if (SearchBox.Text.Length > 0) SearchBox.Clear();
        ReloadCards(id);
        CardsList.ScrollIntoView(SelectedCard);
        UpdateStatus(message);
    }

    private void ReloadCards(Guid? selectId = null)
    {
        var query = SearchBox.Text.Trim();
        var filtered = _cards.GetAll().Where(card => query.Length == 0 ||
            card.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            card.Tags.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            card.Note.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        var id = selectId ?? SelectedCard?.Id;
        var index = CardsList.SelectedIndex;
        _reloading = true;
        try
        {
            CardsList.ItemsSource = filtered;
            CardsList.SelectedItem = filtered.FirstOrDefault(card => card.Id == id) ??
                (filtered.Count == 0 ? null : filtered[Math.Clamp(index, 0, filtered.Count - 1)]);
        }
        finally { _reloading = false; }
        StartReview();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ReloadCards();

    private void CardsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_reloading) StartReview();
    }

    private void StartReview()
    {
        _showingAnswer = false;
        _gradedThisView = false;
        _questionLoaded = false;
        RefreshSelectedCard();
    }

    private void RefreshSelectedCard()
    {
        var card = SelectedCard;
        if (card is null)
        {
            ShowEmptyState();
            return;
        }

        EmptyState.Visibility = Visibility.Collapsed;
        CardView.Visibility = Visibility.Visible;
        CardTitle.Text = card.DisplayTitle;
        CardMeta.Text = string.IsNullOrWhiteSpace(card.SourceWindowTitle)
            ? card.DisplayMeta : $"{card.DisplayMeta}  ·  {card.SourceWindowTitle}";
        CardTags.Text = string.IsNullOrWhiteSpace(card.Tags) ? card.Category : $"{card.Category}  ·  {card.Tags}";
        CardReviewStats.Text = card.DisplayStats;
        RefreshCardImage(card);
    }

    private void RefreshCardImage(ReviewCard card)
    {
        CardImage.Source = ExpandedCardImage.Source = null;
        ImageError.Text = string.Empty;
        var path = _showingAnswer ? card.AnswerImagePath : card.QuestionImagePath;
        var label = _showingAnswer ? "正确一打" : "错误一打";
        try
        {
            CardImage.Source = ScreenCaptureService.LoadImage(path);
        }
        catch (Exception)
        {
            ImageError.Text = $"{label}的图片缺失、无法访问或已损坏。请从备份恢复，或跳到下一题。";
        }
        if (!_showingAnswer) _questionLoaded = CardImage.Source != null;
        ExpandButton.IsEnabled = CardImage.Source != null;
        ImageBadgeText.Text = label;
        ImageBadge.Background = new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(_showingAnswer ? "#147D64" : "#D9A52B"));
        ImageBadgeText.Foreground = _showingAnswer ? Brushes.White : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1D2528"));
        RevealButton.Content = _showingAnswer ? "返回错误一打" : "显示正确一打";
        CardNote.Text = !_showingAnswer ? string.Empty : string.IsNullOrWhiteSpace(card.Note) ? "未添加注释" : card.Note;
        NoteScroll.Visibility = ReviewActions.Visibility = _showingAnswer ? Visibility.Visible : Visibility.Collapsed;
        NoteScroll.ScrollToTop();
        ExpandedNoteScroll.ScrollToTop();
        CorrectButton.IsEnabled = WrongButton.IsEnabled = CanGrade;
        if (ExpandedImageView.Visibility == Visibility.Visible) RefreshExpandedCard(card);
    }

    private bool CanGrade => _showingAnswer && !_gradedThisView && _questionLoaded && CardImage.Source != null;

    private void ShowEmptyState()
    {
        CloseExpandedImage();
        CardImage.Source = null;
        CardNote.Text = ImageError.Text = string.Empty;
        var searching = !string.IsNullOrWhiteSpace(SearchBox.Text);
        EmptyTitle.Text = searching ? "没有匹配的错题" : "还没有错题";
        EmptyHint.Text = searching ? "可搜索分类、标签和注释，或清空搜索查看所有题目。" :
            "在 MAKA 复盘中打开错误一打，按一次截图快捷键。切到同一巡的正确一打，再按一次即可编辑错题。";
        EmptyAction.Content = searching ? "清空搜索" : "手动截图";
        EmptyState.Visibility = Visibility.Visible;
        CardView.Visibility = Visibility.Collapsed;
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCard is not { } card)
        {
            return;
        }

        _showingAnswer = !_showingAnswer;
        RefreshCardImage(card);
    }

    private void ExpandImage_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCard is not { } card || CardImage.Source is null)
        {
            return;
        }

        ExpandedImageView.Visibility = Visibility.Visible;
        RefreshExpandedCard(card);
        ExpandedRevealButton.Focus();
    }

    private void RefreshExpandedCard(ReviewCard card)
    {
        ExpandedCardImage.Source = CardImage.Source;
        ExpandedCardTitle.Text = card.DisplayTitle;
        ExpandedImageBadgeText.Text = ImageBadgeText.Text;
        ExpandedImageBadge.Background = ImageBadge.Background;
        ExpandedImageBadgeText.Foreground = ImageBadgeText.Foreground;
        ExpandedCardReviewStats.Text = card.DisplayStats;
        ExpandedReviewActions.Visibility = ReviewActions.Visibility;
        ExpandedRevealButton.Content = RevealButton.Content;
        ExpandedCorrectButton.IsEnabled = ExpandedWrongButton.IsEnabled = CanGrade;
    }

    private void CloseExpandedImage_Click(object sender, RoutedEventArgs e) => CloseExpandedImage();

    private void CloseExpandedImage()
    {
        ExpandedImageView.Visibility = Visibility.Collapsed;
        ExpandedCardImage.Source = null;
    }

    private void CorrectAnswer_Click(object sender, RoutedEventArgs e) => RecordReview(correct: true);

    private void WrongAnswer_Click(object sender, RoutedEventArgs e) => RecordReview(correct: false);

    private void RecordReview(bool correct)
    {
        if (SelectedCard is not { } card || !CanGrade) return;
        try
        {
            _cards.RecordReview(card, correct);
        }
        catch (Exception ex)
        {
            ReportFailure("评分未保存", ex);
            return;
        }
        _gradedThisView = true;
        var result = correct ? "已记录做对" : "已记录做错";
        if (MoveToNextCard()) UpdateStatus($"{result}，已切换到下一题");
        else
        {
            CardReviewStats.Text = ExpandedCardReviewStats.Text = card.DisplayStats;
            CorrectButton.IsEnabled = WrongButton.IsEnabled = false;
            ExpandedCorrectButton.IsEnabled = ExpandedWrongButton.IsEnabled = false;
            UpdateStatus($"{result}，已是最后一题");
        }
    }

    private void PreviousCard_Click(object sender, RoutedEventArgs e)
    {
        if (CardsList.SelectedIndex > 0)
        {
            CardsList.SelectedIndex--;
            CardsList.ScrollIntoView(CardsList.SelectedItem);
        }
    }

    private void NextCard_Click(object sender, RoutedEventArgs e)
    {
        MoveToNextCard();
    }

    private bool MoveToNextCard()
    {
        if (CardsList.SelectedIndex >= 0 && CardsList.SelectedIndex < CardsList.Items.Count - 1)
        {
            CardsList.SelectedIndex++;
            CardsList.ScrollIntoView(CardsList.SelectedItem);
            return true;
        }

        return false;
    }

    private void EditCard_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCard is not { } card || _captureBusy) return;
        _captureBusy = true;
        try
        {
            var question = ScreenCaptureService.LoadImage(card.QuestionImagePath);
            var editor = new CardEditorWindow(question, ScreenCaptureService.LoadImage(card.AnswerImagePath),
                _settings.Categories, card)
            {
                Owner = this,
                SaveCard = view => _cards.Edit(card, view.Category, view.Tags, view.Note,
                    !ReferenceEquals(view.Question, question))
            };
            if (editor.ShowDialog() != true) return;
            SaveCategories(editor.Categories);
            ReloadCards(card.Id);
            UpdateStatus("错题修改已保存");
        }
        catch (Exception ex) { ReportFailure("无法编辑，请检查题面和答案图片", ex); }
        finally { _captureBusy = false; }
    }

    private void DeleteCard_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCard is not { } card)
        {
            return;
        }

        var result = MessageBox.Show(
            "确定删除这道错题及两张截图吗？此操作无法撤销。",
            "删除错题",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            var removed = _cards.Delete(card);
            ReloadCards();
            UpdateStatus(removed ? "错题已删除" : "错题已移除，部分图片未能删除，请检查数据目录");
        }
        catch (Exception ex) { ReportFailure("无法删除错题", ex); }
    }

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        AppPaths.EnsureCreated();
        Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.Root) { UseShellExecute = true });
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_exporting || _captureBusy) return;
        _exporting = true;
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "导出错题集备份",
                Filter = "ZIP 备份 (*.zip)|*.zip",
                FileName = $"雀魂错题集-{DateTime.Now:yyyyMMdd-HHmm}.zip"
            };
            if (dialog.ShowDialog(this) != true) return;
            var path = dialog.FileName;
            IsEnabled = false;
            UpdateStatus("正在导出备份，请稍候…");
            await Task.Run(() => _cards.ExportBackup(path));
            UpdateStatus("备份已导出");
        }
        catch (Exception ex)
        {
            IsEnabled = true;
            UpdateStatus("备份导出失败");
            ReportFailure("无法导出备份", ex);
        }
        finally
        {
            IsEnabled = true;
            _exporting = false;
        }
    }

    private void ResetCaptureSession()
    {
        _pendingQuestion = null;
        _pendingCrop = null;
        _pendingTarget = null;
        UpdateStatus();
    }

    private void ReportFailure(string title, Exception ex) =>
        MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private bool TrySaveSettings()
    {
        try
        {
            _settingsRepository.Save(_settings);
            return true;
        }
        catch (Exception ex)
        {
            ReportFailure("设置未能保存", ex);
            return false;
        }
    }

    private void SaveCategories(IReadOnlyList<string> categories)
    {
        _settings.Categories = [.. categories];
        _settings.Normalize();
        TrySaveSettings();
    }

    private void UpdateStatus(string? message = null)
    {
        if (StatusText is null)
        {
            return;
        }

        StatusText.Text = message ?? $"快捷键：{_settings.HotkeyDisplay}  ·  {_cards.GetAll().Count} 道错题";
    }

    private static void ShowToast(string title, string body, int seconds = 3)
    {
        new StatusToast(title, body, TimeSpan.FromSeconds(seconds)).Show();
    }
}

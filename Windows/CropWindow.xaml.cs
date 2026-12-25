using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using MajsoulReview.Models;

namespace MajsoulReview.Windows;

public partial class CropWindow : Window
{
    private readonly BitmapSource _source;
    private const int MinimumPixels = 40;
    private Point? _dragStart;
    private NormalizedCrop? _selection;
    private NormalizedCrop? _previousSelection;

    public CropWindow(BitmapSource source)
    {
        _source = source;
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        PreviewImage.Source = source;
    }

    public NormalizedCrop? SelectedCrop { get; private set; }

    private void ImageHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(ImageHost);
        var imageRect = GetRenderedImageRect();
        if (_dragStart is not null || !imageRect.Contains(point) || !ImageHost.CaptureMouse())
        {
            return;
        }

        _previousSelection = _selection;
        _dragStart = Normalize(point, imageRect);
        UpdateSelection(point, imageRect);
    }

    private void ImageHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is null)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelDrag();
            return;
        }

        UpdateSelection(e.GetPosition(ImageHost), GetRenderedImageRect());
    }

    private void ImageHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart is null)
        {
            return;
        }

        UpdateSelection(e.GetPosition(ImageHost), GetRenderedImageRect(), complete: true);
    }

    private void ImageHost_LostMouseCapture(object sender, MouseEventArgs e) => CancelDrag();
    private void Window_Deactivated(object? sender, EventArgs e) => CancelDrag();
    private void ImageHost_SizeChanged(object sender, SizeChangedEventArgs e) => RenderSelection();

    private void CancelDrag()
    {
        if (_dragStart is null)
        {
            return;
        }

        _dragStart = null;
        _selection = _previousSelection;
        if (ImageHost.IsMouseCaptured)
        {
            ImageHost.ReleaseMouseCapture();
        }

        RenderSelection();
    }

    private void UpdateSelection(Point current, Rect imageRect, bool complete = false)
    {
        if (_dragStart is not Point start || imageRect.IsEmpty)
        {
            CancelDrag();
            return;
        }

        var area = new Rect(start, Normalize(current, imageRect));
        _selection = new NormalizedCrop(area.X, area.Y, area.Width, area.Height);
        if (complete)
        {
            _dragStart = null;
            ImageHost.ReleaseMouseCapture();
        }

        RenderSelection();
    }

    private void RenderSelection()
    {
        var image = GetRenderedImageRect();
        if (_selection is null || image.IsEmpty)
        {
            SelectionRectangle.Visibility = Visibility.Collapsed;
            ConfirmButton.IsEnabled = false;
            SelectionText.Text = "尚未选择区域";
            return;
        }

        Canvas.SetLeft(SelectionRectangle, image.Left + _selection.X * image.Width);
        Canvas.SetTop(SelectionRectangle, image.Top + _selection.Y * image.Height);
        SelectionRectangle.Width = _selection.Width * image.Width;
        SelectionRectangle.Height = _selection.Height * image.Height;
        SelectionRectangle.Visibility = Visibility.Visible;

        var width = Math.Round(_selection.Width * _source.PixelWidth);
        var height = Math.Round(_selection.Height * _source.PixelHeight);
        var valid = width >= MinimumPixels && height >= MinimumPixels;
        ConfirmButton.IsEnabled = valid && _dragStart is null;
        SelectionText.Text = valid
            ? $"选区 {width} × {height} 像素"
            : $"请至少框选 {MinimumPixels} × {MinimumPixels} 像素";
    }

    private Rect GetRenderedImageRect()
    {
        var scale = Math.Min(ImageHost.ActualWidth / _source.Width, ImageHost.ActualHeight / _source.Height);
        if (scale <= 0)
        {
            return Rect.Empty;
        }

        var width = _source.Width * scale;
        var height = _source.Height * scale;
        return new Rect((ImageHost.ActualWidth - width) / 2, (ImageHost.ActualHeight - height) / 2, width, height);
    }

    private static Point Normalize(Point point, Rect image) => new(
        Math.Clamp((point.X - image.Left) / image.Width, 0, 1),
        Math.Clamp((point.Y - image.Top) / image.Height, 0, 1));

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmButton.IsEnabled || _selection is null)
        {
            return;
        }

        SelectedCrop = _selection;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
        }
    }
}

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SmbFleetBrowser.ViewModels;

namespace SmbFleetBrowser.Views;

/// <summary>
/// Renders the RFB framebuffer into a WriteableBitmap and maps pointer/keyboard input back to framebuffer coordinates.
/// </summary>
public partial class VncViewerWindow : Window
{
    private WriteableBitmap? _bitmap;
    private int _buttonMask;
    private VncViewerViewModel? _viewModel;

    public VncViewerWindow()
    {
        InitializeComponent();

        RemoteSurface.Focusable = true;
        RemoteSurface.PointerMoved += OnPointerMoved;
        RemoteSurface.PointerPressed += OnPointerPressed;
        RemoteSurface.PointerReleased += OnPointerReleased;
        RemoteSurface.PointerWheelChanged += OnPointerWheelChanged;
        RemoteSurface.AddHandler(KeyDownEvent, OnRemoteKeyDown, RoutingStrategies.Tunnel);
        RemoteSurface.AddHandler(KeyUpEvent, OnRemoteKeyUp, RoutingStrategies.Tunnel);

        DataContextChanged += OnDataContextChanged;
        Opened += OnOpened;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.FrameReady -= RenderFrame;
        }

        _viewModel = DataContext as VncViewerViewModel;
        if (_viewModel is null)
        {
            return;
        }

        _viewModel.FrameReady += RenderFrame;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        RemoteSurface.Focus();
        if (DataContext is VncViewerViewModel vm)
        {
            _ = vm.ConnectCommand.ExecuteAsync(null);
        }
    }

    private void RenderFrame()
    {
        if (_viewModel is null)
        {
            return;
        }

        var width = _viewModel.FrameWidth;
        var height = _viewModel.FrameHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        if (_bitmap is null
            || _bitmap.PixelSize.Width != width
            || _bitmap.PixelSize.Height != height)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(
                new PixelSize(width, height),
                new Vector(96, 96),
                PixelFormat.Bgra8888,
                AlphaFormat.Opaque);
            FrameImage.Source = _bitmap;
        }

        var pixels = _viewModel.Framebuffer;
        var rowBytes = width * 4;
        if (pixels.Length < rowBytes * height)
        {
            return;
        }

        using (var locked = _bitmap.Lock())
        {
            if (locked.RowBytes == rowBytes)
            {
                Marshal.Copy(pixels, 0, locked.Address, rowBytes * height);
            }
            else
            {
                for (var row = 0; row < height; row++)
                {
                    Marshal.Copy(pixels, row * rowBytes, IntPtr.Add(locked.Address, row * locked.RowBytes), rowBytes);
                }
            }
        }

        FrameImage.InvalidateVisual();
    }

    private bool TryMapPoint(Point point, out int x, out int y)
    {
        x = 0;
        y = 0;

        if (_viewModel is null || _viewModel.FrameWidth <= 0 || _viewModel.FrameHeight <= 0)
        {
            return false;
        }

        var width = _viewModel.FrameWidth;
        var height = _viewModel.FrameHeight;
        var bounds = RemoteSurface.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return false;
        }

        // Image is Stretch="Uniform": one scale for both axes, centred in the surface.
        var scale = Math.Min(bounds.Width / width, bounds.Height / height);
        var mappedX = (point.X - (bounds.Width - width * scale) / 2) / scale;
        var mappedY = (point.Y - (bounds.Height - height * scale) / 2) / scale;

        if (mappedX < 0 || mappedY < 0 || mappedX >= width || mappedY >= height)
        {
            return false;
        }

        x = (int)mappedX;
        y = (int)mappedY;
        return true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_viewModel is null || !_viewModel.IsConnected)
        {
            return;
        }

        if (TryMapPoint(e.GetPosition(RemoteSurface), out var x, out var y))
        {
            _viewModel.SendPointer(x, y, _buttonMask);
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        RemoteSurface.Focus();

        if (_viewModel is null || !_viewModel.IsConnected)
        {
            return;
        }

        var properties = e.GetCurrentPoint(RemoteSurface).Properties;
        if (properties.IsLeftButtonPressed)
        {
            _buttonMask |= 1;
        }

        if (properties.IsMiddleButtonPressed)
        {
            _buttonMask |= 2;
        }

        if (properties.IsRightButtonPressed)
        {
            _buttonMask |= 4;
        }

        e.Pointer.Capture(RemoteSurface);

        if (TryMapPoint(e.GetPosition(RemoteSurface), out var x, out var y))
        {
            _viewModel.SendPointer(x, y, _buttonMask);
        }

        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_viewModel is null || !_viewModel.IsConnected)
        {
            return;
        }

        var properties = e.GetCurrentPoint(RemoteSurface).Properties;
        if (!properties.IsLeftButtonPressed)
        {
            _buttonMask &= ~1;
        }

        if (!properties.IsMiddleButtonPressed)
        {
            _buttonMask &= ~2;
        }

        if (!properties.IsRightButtonPressed)
        {
            _buttonMask &= ~4;
        }

        e.Pointer.Capture(null);

        if (TryMapPoint(e.GetPosition(RemoteSurface), out var x, out var y))
        {
            _viewModel.SendPointer(x, y, _buttonMask);
        }

        e.Handled = true;
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_viewModel is null || !_viewModel.IsConnected)
        {
            return;
        }

        if (e.Delta.Y != 0 && TryMapPoint(e.GetPosition(RemoteSurface), out var x, out var y))
        {
            _viewModel.SendWheel(x, y, e.Delta.Y > 0);
        }

        e.Handled = true;
    }

    private void OnRemoteKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null || !_viewModel.IsConnected)
        {
            return;
        }

        _viewModel.SendKey(e.Key, pressed: true, e.KeyModifiers);
        e.Handled = true;
    }

    private void OnRemoteKeyUp(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null || !_viewModel.IsConnected)
        {
            return;
        }

        _viewModel.SendKey(e.Key, pressed: false, e.KeyModifiers);
        e.Handled = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.FrameReady -= RenderFrame;
            _ = _viewModel.StopSessionAsync();
        }

        _bitmap?.Dispose();
        _bitmap = null;

        base.OnClosed(e);
    }
}

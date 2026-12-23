using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Overture.Demo;

/// <summary>
/// Records a window as the frames of a GIF, with a mouse pointer drawn in, since a window rendered off screen has
/// none. Moves and clicks go to the window as real pointer input, so hover and press states show.
/// </summary>
internal sealed class Recording(Window window, string folder)
{
    /// <summary>The time each frame of a pointer move is shown: 25 frames a second.</summary>
    private const int MoveStep = 40;

    private readonly Geometry _pointerShape = Geometry.Parse("M0,0 L0,17 L4,13.2 L7,19.5 L9.6,18.4 L6.8,12.2 L12,12 Z");
    private readonly IPen _pointerOutline = new Pen(Brushes.Black, 1.2, lineJoin: PenLineJoin.Round);
    private readonly IBrush _pressFill = new SolidColorBrush(Color.FromArgb(70, 0, 103, 192));
    private readonly IPen _pressOutline = new Pen(new SolidColorBrush(Color.FromArgb(170, 0, 103, 192)), 2);

    private readonly List<Frame> _frames = [];
    private Point _pointer = new(820, 230);
    private bool _pressed;

    public IReadOnlyList<Frame> Frames => _frames;

    /// <summary>Adds the window as it is now, shown for <paramref name="milliseconds"/>.</summary>
    public void Shot(int milliseconds)
    {
        Settle();
        var path = Path.Combine(folder, $"{_frames.Count:D4}.png");
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The window rendered no frame.");
        using var composed = new RenderTargetBitmap(frame.PixelSize, frame.Dpi);
        using (var context = composed.CreateDrawingContext())
        {
            context.DrawImage(frame, new Rect(frame.Size));
            if (_pressed)
            {
                context.DrawEllipse(_pressFill, _pressOutline, _pointer, 15, 15);
            }

            using (context.PushTransform(Matrix.CreateTranslation(_pointer.X, _pointer.Y)))
            {
                context.DrawGeometry(Brushes.White, _pointerOutline, _pointerShape);
            }
        }

        composed.Save(path, PngBitmapEncoderOptions.Default);
        _frames.Add(new Frame(path, milliseconds));
    }

    /// <summary>Saves the window as it is now, without the pointer, apart from the GIF's frames.</summary>
    public void Still(string path)
    {
        Settle();
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The window rendered no frame.");
        frame.Save(path, PngBitmapEncoderOptions.Default);
    }

    /// <summary>Moves the pointer to <paramref name="target"/>, easing in and out, over about <paramref name="milliseconds"/>.</summary>
    public void MoveTo(Point target, int milliseconds)
    {
        var start = _pointer;
        var steps = Math.Max(1, milliseconds / MoveStep);
        for (var step = 1; step <= steps; step++)
        {
            var t = (double)step / steps;
            var eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
            _pointer = start + (target - start) * eased;
            window.MouseMove(_pointer, _pressed ? RawInputModifiers.LeftMouseButton : RawInputModifiers.None);
            Shot(MoveStep);
        }
    }

    /// <summary>Moves to the middle of <paramref name="target"/>, or left of it by a share of its width, and clicks.</summary>
    public async Task ClickAsync(Control target, int hold, double shiftLeft = 0)
    {
        Settle();
        var size = target.Bounds.Size;
        var point = target.TranslatePoint(new Point(size.Width * (0.5 - shiftLeft), size.Height / 2), window) ??
            throw new InvalidOperationException($"{target.Name ?? target.GetType().Name} is not in the window.");
        await ClickAsync(point, hold);
    }

    /// <summary>Moves to <paramref name="point"/> of the window and clicks.</summary>
    public async Task ClickAsync(Point point, int hold)
    {
        MoveTo(point, 520);
        Shot(140);
        _pressed = true;
        window.MouseDown(point, MouseButton.Left);
        Shot(90);
        window.MouseUp(point, MouseButton.Left);
        _pressed = false;

        // Inspector bodies load in the background.
        await Task.Delay(300);
        Shot(hold);
    }

    /// <summary>Moves to the middle of <paramref name="target"/> and drags it by <paramref name="offset"/>.</summary>
    public void Drag(Control target, Vector offset, int hold)
    {
        Settle();
        var point = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window) ??
            throw new InvalidOperationException($"{target.Name ?? target.GetType().Name} is not in the window.");
        MoveTo(point, 520);
        Shot(140);
        _pressed = true;
        window.MouseDown(point, MouseButton.Left);
        MoveTo(point + offset, 600);
        window.MouseUp(_pointer, MouseButton.Left);
        _pressed = false;
        Shot(hold);
    }

    public void PressEnter()
    {
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
    }

    /// <summary>Types <paramref name="text"/> into the focused control, a character at a time.</summary>
    public async Task TypeAsync(string text)
    {
        foreach (var character in text)
        {
            window.KeyTextInput(character.ToString());
            await Task.Delay(30);
            Shot(110);
        }
    }

    public async Task UntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting for {what}.");
            }

            await Task.Delay(50);
            Settle();
        }
    }

    private void Settle()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }
}

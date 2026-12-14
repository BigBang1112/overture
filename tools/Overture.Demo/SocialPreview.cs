using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Overture.Demo;

/// <summary>
/// Renders the repository's social preview: the name and what Overture does beside a screenshot, at the 1280 × 640
/// GitHub asks for. Upload it in the repository's settings, under Social preview.
/// </summary>
internal static class SocialPreview
{
    public const string FileName = "social-preview.png";

    public static void Render(string screenshotPath, string path)
    {
        var sans = new FontFamily("avares://Overture.Desktop/Assets/Fonts#Rubik");
        using var screenshot = new Bitmap(screenshotPath);
        using var icon = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Overture.png"));

        var text = new StackPanel
        {
            Margin = new Thickness(80, 0, 0, 0),
            Width = 450,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Image { Source = icon, Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Left },
                new TextBlock
                {
                    Text = "Overture",
                    FontFamily = sans,
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 84,
                    Foreground = Brushes.White,
                    Margin = new Thickness(0, 28, 0, 0)
                },
                new TextBlock
                {
                    Text = "HTTP debugging proxy for Windows, macOS, and Linux",
                    FontFamily = sans,
                    FontSize = 30,
                    LineHeight = 40,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(Color.Parse("#C9D1D9")),
                    Margin = new Thickness(0, 14, 0, 0)
                }
            }
        };

        // The screenshot runs off the right and bottom edges, so the request list and the start of the inspector
        // stay large enough to read. A canvas lets it keep its size past the window's edge.
        var window = new Window
        {
            Width = 1280,
            Height = 640,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#0F141B"), 0), new GradientStop(Color.Parse("#1A2433"), 1) }
            },
            Content = new Grid
            {
                Children =
                {
                    text,
                    new Canvas
                    {
                        Children =
                        {
                            new Border
                            {
                                [Canvas.LeftProperty] = 570.0,
                                [Canvas.TopProperty] = 150.0,
                                CornerRadius = new CornerRadius(14),
                                BoxShadow = BoxShadows.Parse("0 24 64 0 #B0000000"),
                                Child = new Panel
                                {
                                    Children =
                                    {
                                        new Border
                                        {
                                            CornerRadius = new CornerRadius(14),
                                            ClipToBounds = true,
                                            Child = new Image
                                            {
                                                Source = screenshot,
                                                Width = screenshot.Size.Width * 0.72,
                                                Height = screenshot.Size.Height * 0.72,
                                                Stretch = Stretch.Fill
                                            }
                                        },

                                        // Drawn over the screenshot, which would otherwise cover the outline where
                                        // the corner curves.
                                        new Border
                                        {
                                            CornerRadius = new CornerRadius(14),
                                            BorderBrush = new SolidColorBrush(Color.Parse("#3A4452")),
                                            BorderThickness = new Thickness(1)
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        };

        TextOptions.SetTextRenderingMode(window, TextRenderingMode.Antialias);
        window.Show();
        for (var pass = 0; pass < 3; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The preview rendered no frame.");
        frame.Save(path, PngBitmapEncoderOptions.Default);
        window.Close();
    }
}

using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Navigatueur.App.Services;

/// <summary>
/// Turns a page's picture into the small image shown on the tab column's
/// hover card, off the UI thread — always on the same thread, and that's the
/// point. WPF gives a Dispatcher to any thread that makes a bitmap, and each
/// Dispatcher registers a window class that outlives its thread. Decoding on
/// pool threads, which come and go, left one behind every time, until the
/// 16 000 or so the whole Windows session shares ran out after a few days.
/// </summary>
public static class PreviewDecoder
{
    /// <summary>Width the picture is decoded at: the card shows it about 260 px wide, this leaves room for a 150 % display.</summary>
    private const int PixelWidth = 420;

    private static readonly Lazy<Dispatcher> Worker = new(StartWorker);

    public static Task<ImageSource> DecodeAsync(byte[] jpeg) => Worker.Value.InvokeAsync(() => Decode(jpeg)).Task;

    private static Dispatcher StartWorker()
    {
        var started = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            try
            {
                started.SetResult(Dispatcher.CurrentDispatcher);
            }
            catch (Exception ex)
            {
                // No room left for a window class (other programs leak them too): no previews, but no crash either.
                started.SetException(ex);
                return;
            }

            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "Aperçus des onglets",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return started.Task.GetAwaiter().GetResult();
    }

    private static ImageSource Decode(byte[] jpeg)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = PixelWidth;
        image.StreamSource = new MemoryStream(jpeg);
        image.EndInit();
        image.Freeze();
        return image;
    }
}

using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBox.App;

static class BlockFaceChecks
{
    public static void Run(Action<bool, string> check)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var type = typeof(StageWindow).GetNestedType("StageSurface", BindingFlags.NonPublic)!;
        var print = type.GetMethod("BlockPrint", flags)!.CreateDelegate<Func<string, bool, Drawing>>();
        var grass = (ImageDrawing)print("harp", false);
        check(grass.IsFrozen && ReferenceEquals(grass, print("harp", false)), "舞台使用已冻结的方块贴图缓存");

        var image = (BitmapSource)grass.ImageSource;
        int w = image.PixelWidth, h = image.PixelHeight;
        var pixels = new byte[4 * w * h];
        image.CopyPixels(pixels, 4 * w, 0);
        bool topGreen = true, sidesBrown = true, opaque = true;
        for (int y = 0; y < h; y++)
        {
            // Inside the silhouette each scan line must be solid across all face joins.
            int left = 0, right = w - 1;
            int Alpha(int x) => pixels[4 * (y * w + x) + 3];
            while (left < right && Alpha(left) < 255) left++;
            while (right > left && Alpha(right) < 255) right--;
            for (int x = left; x < right; x++) opaque &= Alpha(x) == 255;

            // Sample inside the top diamond and across the lower part of both side faces.
            for (int x = w * 3 / 8; x < w * 5 / 8; x++)
            {
                int i = 4 * (y * w + x);
                if (y >= h / 8 && y < h / 3) topGreen &= pixels[i + 1] > pixels[i + 2];
                if (y >= h * 2 / 3 && y < h * 3 / 4) sidesBrown &= pixels[i + 2] > pixels[i + 1];
            }
        }
        check(topGreen && sidesBrown, "草方块顶面为草皮，两侧下部为泥土");
        check(opaque, "草方块三个投影面接缝无透底");
    }
}

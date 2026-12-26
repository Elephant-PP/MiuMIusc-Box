using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBox.App;

static class InstrumentArtChecks
{
    // The orchestra is drawn in two inks. A stray gradient, outline or third colour would break the set.
    public static void Run(Action<bool, string> check)
    {
        const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;
        var surface = typeof(StageWindow).GetNestedType("StageSurface", BindingFlags.NonPublic)!;
        var kinds = Enum.GetValues(surface.GetNestedType("Instrument", BindingFlags.NonPublic)!).Cast<object>()
            .Where(kind => kind.ToString() is not ("Block" or "Count")).ToArray();
        var make = surface.GetMethod("Print", Static)!;
        BitmapSource Image(object kind, int look, bool fine) =>
            (BitmapSource)((ImageDrawing)make.Invoke(null, [kind, look, fine, look == 0 ? Color.FromRgb(0x5C, 0xB8, 0xFF) : Color.FromRgb(0x1E, 0x6E, 0xF4)])!).ImageSource;

        foreach (int look in new[] { 0, 1 })
        {
            uint body = look == 0 ? 0xFFE5E5EA : 0xFF3A3A3C, voice = look == 0 ? 0xFF5CB8FF : 0xFF1E6EF4;
            var wrong = new List<string>();
            var cropped = new List<string>();
            foreach (var kind in kinds)
            {
                var image = Image(kind, look, false);
                var pixels = new uint[image.PixelWidth * image.PixelHeight];
                image.CopyPixels(pixels, image.PixelWidth * 4, 0);
                int solid = pixels.Count(p => p >> 24 == 255), first = pixels.Count(p => p == body), second = pixels.Count(p => p == voice);
                // Where the two blocks meet, an antialiased pixel may mix them. Nothing else may appear.
                static int Channel(uint p, int shift) => (int)(p >> shift & 255);
                bool stray = pixels.Any(p =>
                {
                    if (p >> 24 != 255) return false;
                    double mix = (Channel(p, 16) - Channel(body, 16)) / (double)(Channel(voice, 16) - Channel(body, 16));
                    return mix is < -.02 or > 1.02 || new[] { 0, 8 }.Any(shift =>
                        Math.Abs(Channel(body, shift) + mix * (Channel(voice, shift) - Channel(body, shift)) - Channel(p, shift)) > 10);
                });
                if (first < 200 || second < 100 || stray || first + second < solid * .8)
                    wrong.Add($"{kind} {first}/{second}/{solid}");
                int w = image.PixelWidth, h = image.PixelHeight;
                if (pixels.Where((p, i) => p >> 24 > 0 && (i % w == 0 || i % w == w - 1 || i < w || i >= w * (h - 1))).Any())
                    cropped.Add(kind.ToString()!);
            }
            check(wrong.Count == 0, $"{kinds.Length} 种管弦乐器只用两种平涂颜色（{(look == 0 ? "深色" : "浅色")}）{string.Join(", ", wrong)}");
            check(cropped.Count == 0, $"乐器插画完整落在画板内 {string.Join(", ", cropped)}");
        }
        check(ReferenceEquals(Image(kinds[0], 0, true), Image(kinds[0], 0, true)) &&
              Image(kinds[0], 0, true).PixelWidth == 2 * Image(kinds[0], 0, false).PixelWidth,
            "乐器插画只烘焙一次，大舞台使用更清晰的一份");
    }
}

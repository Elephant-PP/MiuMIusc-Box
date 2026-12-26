using System.Windows;
using System.Windows.Media;

namespace MusicBox.App;

/// <summary>
/// Shared UI faces. Chinese uses 幼圆 (YouYuan), which comes with Chinese Windows or Office and is not
/// redistributed here. Its Latin is a typewriter serif, so an embedded rounded face leads the list with
/// letters, tabular digits and symbols only. Without 幼圆, Chinese falls back to 苹方 if installed,
/// then to the full embedded rounded face.
/// </summary>
public static class StudioType
{
    public static FontFamily Family { get; } = new(
        new Uri("pack://application:,,,/MusicBox.App;component/"),
        "./Fonts/#MusicBox Latin, YouYuan, PingFang SC, ./Fonts/#MusicBox Rounded, MiSans, Segoe UI Variable Text, Microsoft YaHei UI");
    internal static readonly Typeface Label = new(Family, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    internal static readonly Typeface Strong = new(Family, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
}

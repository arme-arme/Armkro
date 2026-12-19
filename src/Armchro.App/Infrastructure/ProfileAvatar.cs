using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Armchro.Core.Logging;
using Armchro.Core.Profiles;

namespace Armchro.App.Infrastructure;

/// <summary>The round picture of a profile: its own picture, or its icon (or initial) on its colour.</summary>
internal static class ProfileAvatar
{
    private const int PictureSize = 256;
    private const long MaxFileSize = 25 * 1024 * 1024;

    public static Border Create(ProfileInfo profile, double size) => Create(profile, size, LoadPicture(profile));

    public static Border Create(ProfileInfo profile, double size, ImageSource? picture) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Background = Background(profile, picture),
        Child = picture is not null ? null : new TextBlock
        {
            Text = profile.Initials,
            Foreground = Brushes.Black,
            FontSize = Math.Round(size * 0.42),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    public static Brush? Background(ProfileInfo profile, ImageSource? picture) => picture is not null
        ? new ImageBrush(picture) { Stretch = Stretch.UniformToFill }
        : new HexToBrushConverter().Convert(profile.Color, typeof(Brush), null!, System.Globalization.CultureInfo.InvariantCulture) as Brush;

    /// <summary>The profile's saved picture; null (icon and colour are shown) when it has none or it cannot be read.</summary>
    public static ImageSource? LoadPicture(ProfileInfo profile)
    {
        if (!profile.HasPicture)
        {
            return null;
        }

        try
        {
            return Decode(File.ReadAllBytes(ProfileManager.PicturePath(profile.Id))); // read at once: the file must not stay open
        }
        catch (Exception ex)
        {
            Log.Warn($"The picture of profile {profile.Id} could not be read.", ex);
            return null;
        }
    }

    public static ImageSource Decode(byte[] png)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>
    /// Reads an image file the user chose and returns its centre square as a small PNG. Only the pixels are kept:
    /// the location, camera and other data photos carry are left behind.
    /// </summary>
    public static byte[] Import(string path)
    {
        if (new FileInfo(path).Length > MaxFileSize)
        {
            throw new InvalidDataException("The picture is larger than 25 MB.");
        }

        var data = File.ReadAllBytes(path);
        var header = BitmapFrame.Create(new MemoryStream(data), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(data);

        // Decoded at the size needed, so a large photo does not need hundreds of megabytes.
        if (header.PixelWidth < header.PixelHeight)
        {
            image.DecodePixelWidth = PictureSize;
        }
        else
        {
            image.DecodePixelHeight = PictureSize;
        }

        image.EndInit();
        var side = Math.Min(image.PixelWidth, image.PixelHeight);
        BitmapSource result = new CroppedBitmap(image, new Int32Rect((image.PixelWidth - side) / 2, (image.PixelHeight - side) / 2, side, side));
        if (Rotation(header) is var angle and not 0)
        {
            result = new TransformedBitmap(result, new RotateTransform(angle));
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(result, null, null, null));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    /// <summary>Phones store photos sideways and note the rotation in the file; Windows' decoder does not apply it.</summary>
    private static double Rotation(BitmapFrame frame)
    {
        try
        {
            return (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") switch
            {
                (ushort)3 => 180,
                (ushort)6 => 90,
                (ushort)8 => 270,
                _ => 0,
            };
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException or IOException)
        {
            return 0; // a format without such data
        }
    }
}

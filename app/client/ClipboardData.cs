// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;

namespace NekoDrop;

/// <summary>
/// Explicit clipboard paste helper (Ctrl+V / Paste button) without any
/// background clipboard monitoring:
///   1. Copied files (FileDrop, blank entries filtered)
///   2. Copied image / screenshot (raw PNG stream or BitmapSource -> temp .png)
///   3. Pure single http(s) URL (sent natively on AirDrop / LocalSend / Quick Share)
///   4. Plain or mixed text (preserved verbatim as UTF-8 .txt)
/// </summary>
static class ClipboardData
{
    const long MaxImageBytes = 64L * 1024 * 1024;

    /// <summary>
    /// Lightweight format-only check for enabling the Paste button when a window
    /// opens or activates (never reads clipboard content or listens in the background).
    /// </summary>
    public static bool CanPaste()
    {
        try
        {
            return Clipboard.ContainsFileDropList()
                || Clipboard.ContainsImage()
                || Clipboard.ContainsText();
        }
        catch (Exception) { return false; }
    }

    public static string[] ExtractClipboard()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null) return [];
            BitmapSource? image = null;
            if (!data.GetDataPresent(DataFormats.FileDrop) && !data.GetDataPresent("PNG") && Clipboard.ContainsImage())
                try { image = Clipboard.GetImage(); } catch (Exception) { }
            return ExtractClipboardData(data, image);
        }
        catch (Exception) { return []; }
    }

    internal static string[] ExtractClipboardData(IDataObject data, BitmapSource? image = null)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop)
                && data.GetData(DataFormats.FileDrop) is string[] files
                && files.Length > 0)
            {
                var valid = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();
                if (valid.Length > 0) return valid;
            }

            if (data.GetDataPresent("PNG")
                && ReadBytes(data.GetData("PNG"), MaxImageBytes) is { Length: > 0 } pngBytes)
                return [Shell.WriteShared("clipboard", "image", ".png", pngBytes)];

            if (image is not null)
            {
                var encoded = EncodePng(image);
                if (encoded is { Length: > 0 })
                    return [Shell.WriteShared("clipboard", "image", ".png", encoded)];
            }

            string? text = null;
            if (data.GetDataPresent(DataFormats.UnicodeText)) text = data.GetData(DataFormats.UnicodeText) as string;
            else if (data.GetDataPresent(DataFormats.Text)) text = data.GetData(DataFormats.Text) as string;
            if (!string.IsNullOrWhiteSpace(text))
            {
                var trimmed = text.Trim();
                if (SendRules.IsSendableUrl(trimmed)) return [trimmed];
                var title = FirstNonEmptyLine(text, 36);
                return [Shell.WriteShared(title, "text", ".txt", Encoding.UTF8.GetBytes(text))];
            }
        }
        catch (Exception) { }
        return [];
    }

    static byte[]? ReadBytes(object? raw, long maxBytes)
    {
        if (raw is byte[] arr) return arr.Length <= maxBytes ? arr : null;
        if (raw is MemoryStream ms) return ms.Length <= maxBytes ? ms.ToArray() : null;
        if (raw is Stream s)
        {
            try
            {
                if (s.CanSeek) s.Position = 0;
                using var copy = new MemoryStream();
                var buf = new byte[16384];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if (copy.Length + n > maxBytes) return null;
                    copy.Write(buf, 0, n);
                }
                return copy.ToArray();
            }
            catch (Exception) { return null; }
        }
        return null;
    }

    static byte[]? EncodePng(BitmapSource image)
    {
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.Length <= MaxImageBytes ? ms.ToArray() : null;
        }
        catch (Exception) { return null; }
    }

    static string FirstNonEmptyLine(string text, int maxLen)
    {
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            return line.Length > maxLen ? line[..maxLen].Trim() : line;
        }
        return "text";
    }

    public static int SelfTest()
    {
        // 1. FileDrop
        var clipFiles = new DataObject();
        clipFiles.SetData(DataFormats.FileDrop, new[] { @"C:\a.png", " ", @"C:\b.pdf" });
        var c0 = ExtractClipboardData(clipFiles);
        if (c0.Length != 2 || c0[0] != @"C:\a.png" || c0[1] != @"C:\b.pdf")
            throw new Exception("clipboard FileDrop failed");

        // 2. Pure URL stays native URL
        var clipUrl = new DataObject();
        clipUrl.SetData(DataFormats.UnicodeText, "  https://github.com/zheznanohana/nekodrop  ");
        var c1 = ExtractClipboardData(clipUrl);
        if (c1.Length != 1 || c1[0] != "https://github.com/zheznanohana/nekodrop")
            throw new Exception("clipboard pure URL failed");

        // 3. Mixed text+URL preserves full verbatim text as .txt
        var clipMixed = new DataObject();
        var mixedText = "https://example.org/doc\r\nMeeting notes";
        clipMixed.SetData(DataFormats.UnicodeText, mixedText);
        var c2 = ExtractClipboardData(clipMixed);
        if (c2.Length != 1 || !File.Exists(c2[0]) || !c2[0].EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            throw new Exception("clipboard mixed text failed");
        try
        {
            if (File.ReadAllText(c2[0], Encoding.UTF8) != mixedText) throw new Exception("clipboard mixed text mismatch");
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(c2[0])!, true); } catch (Exception) { } }

        // 4. Raw PNG stream takes priority over text
        var fakePng = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
        var clipPng = new DataObject();
        clipPng.SetData("PNG", new MemoryStream(fakePng));
        clipPng.SetData(DataFormats.UnicodeText, "https://ignored-when-png-present.example");
        var c3 = ExtractClipboardData(clipPng);
        if (c3.Length != 1 || !File.Exists(c3[0]) || !c3[0].EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new Exception("clipboard PNG stream failed");
        try
        {
            if (!File.ReadAllBytes(c3[0]).SequenceEqual(fakePng)) throw new Exception("clipboard PNG bytes mismatch");
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(c3[0])!, true); } catch (Exception) { } }

        // 5. BitmapSource encodes valid PNG
        var bmp = BitmapSource.Create(2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8);
        var c4 = ExtractClipboardData(new DataObject(), bmp);
        if (c4.Length != 1 || !File.Exists(c4[0]) || !c4[0].EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new Exception("clipboard BitmapSource encode failed");
        try
        {
            var header = File.ReadAllBytes(c4[0]);
            if (header.Length < 8 || header[0] != 0x89 || header[1] != (byte)'P') throw new Exception("encoded PNG header invalid");
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(c4[0])!, true); } catch (Exception) { } }

        Console.WriteLine("PASS ClipboardData self-test (FileDrop, pure URL, verbatim mixed text, raw PNG, BitmapSource)");
        return 0;
    }
}

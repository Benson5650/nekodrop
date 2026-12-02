// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;

namespace NekoDrop;

/// <summary>
/// Extracts sendable items from a WPF drag-and-drop payload:
///   1. Local files (FileDrop)
///   2. Browser-cached virtual files such as dragged webpage images
///      (FileGroupDescriptorW + FileContents, skipping .url/.webloc shortcuts)
///   3. Browser web URLs (UniformResourceLocatorW, UniformResourceLocator,
///      text/x-moz-url, or single-URL UnicodeText/Text)
/// CanDrop() inspects headers only and never reads FileContents or touches disk.
/// </summary>
static class DropData
{
    const int DescriptorSize = 592;       // sizeof(FILEDESCRIPTORW)
    const int AttrOffset = 36;            // dwFileAttributes
    const int NameOffset = 72;            // cFileName[260]
    const int NameBytes = 520;            // 260 * sizeof(WCHAR)
    const uint FileAttrDirectory = 0x10;
    const int MaxVirtualFiles = 16;
    const long MaxVirtualBytes = 64L * 1024 * 1024;

    static readonly Lazy<short> FileContentsFormat = new(() => unchecked((short)RegisterClipboardFormat("FileContents")));

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("ole32.dll")]
    static extern void ReleaseStgMedium(ref STGMEDIUM pmedium);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    static extern UIntPtr GlobalSize(IntPtr hMem);

    public static bool CanDrop(System.Windows.IDataObject data)
    {
        try
        {
            if (HasFileDrop(data)) return true;
            if (ListVirtualFiles(data).Count > 0) return true;
            return ExtractUrl(data) is not null;
        }
        catch (Exception) { return false; }
    }

    public static string[] ExtractDropped(System.Windows.IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop)
                && data.GetData(DataFormats.FileDrop) is string[] paths
                && paths.Length > 0)
                return paths;

            var virtualFiles = ExtractVirtualFiles(data);
            if (virtualFiles.Length > 0) return virtualFiles;

            if (ExtractUrl(data) is { } url) return [url];
        }
        catch (Exception) { }
        return [];
    }

    static bool HasFileDrop(System.Windows.IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop)
        && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 };

    static List<(int Index, string Name)> ListVirtualFiles(System.Windows.IDataObject data)
    {
        var result = new List<(int Index, string Name)>();
        if (!data.GetDataPresent("FileGroupDescriptorW")) return result;
        var bytes = ReadSmallBytes(data.GetData("FileGroupDescriptorW"), 256 * 1024);
        if (bytes is null || bytes.Length < 4) return result;
        var count = BitConverter.ToInt32(bytes, 0);
        if (count <= 0) return result;
        count = Math.Min(count, MaxVirtualFiles);
        for (int i = 0; i < count; i++)
        {
            var offset = 4 + i * DescriptorSize;
            if (offset + DescriptorSize > bytes.Length) break;
            var attrs = BitConverter.ToUInt32(bytes, offset + AttrOffset);
            if ((attrs & FileAttrDirectory) != 0) continue;
            var rawName = Encoding.Unicode.GetString(bytes, offset + NameOffset, NameBytes);
            var nul = rawName.IndexOf('\0');
            if (nul >= 0) rawName = rawName[..nul];
            var name = Path.GetFileName(rawName.Trim());
            if (string.IsNullOrEmpty(name)) continue;
            var ext = Path.GetExtension(name).ToLowerInvariant();
            // Browser address-bar and hyperlink drags carry a virtual .url shortcut;
            // skip it so we fall through to UniformResourceLocatorW and send a native URL.
            if (ext is ".url" or ".webloc") continue;
            result.Add((i, name));
        }
        return result;
    }

    static string[] ExtractVirtualFiles(System.Windows.IDataObject data)
    {
        var descriptors = ListVirtualFiles(data);
        if (descriptors.Count == 0) return [];
        var saved = new List<string>(descriptors.Count);
        foreach (var (index, name) in descriptors)
        {
            var bytes = ReadVirtualContent(data, index);
            if (bytes is null || bytes.Length == 0) continue;
            var ext = Path.GetExtension(name);
            var stem = string.IsNullOrEmpty(ext) ? name : Path.GetFileNameWithoutExtension(name);
            if (string.IsNullOrEmpty(ext)) ext = Shell.PictureExtension(bytes);
            saved.Add(Shell.WriteShared(stem, "image", ext, bytes));
        }
        return [.. saved];
    }

    static byte[]? ReadVirtualContent(System.Windows.IDataObject data, int index)
    {
        if (data is System.Runtime.InteropServices.ComTypes.IDataObject com)
        {
            var fmt = new FORMATETC
            {
                cfFormat = FileContentsFormat.Value,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = index,
                tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL,
            };
            try
            {
                com.GetData(ref fmt, out var medium);
                try
                {
                    if (medium.tymed == TYMED.TYMED_ISTREAM && medium.unionmember != IntPtr.Zero)
                        return ReadComStream(medium.unionmember);
                    if (medium.tymed == TYMED.TYMED_HGLOBAL && medium.unionmember != IntPtr.Zero)
                        return ReadHGlobal(medium.unionmember);
                }
                finally { ReleaseStgMedium(ref medium); }
            }
            catch (Exception) { /* fall back to managed GetData below */ }
        }
        if (index == 0 && data.GetDataPresent("FileContents"))
            return ReadSmallBytes(data.GetData("FileContents"), MaxVirtualBytes);
        return null;
    }

    static byte[]? ReadComStream(IntPtr pStream)
    {
        var obj = Marshal.GetObjectForIUnknown(pStream);
        try
        {
            if (obj is not IStream stream) return null;
            using var ms = new MemoryStream();
            var buf = new byte[65536];
            var pcbRead = Marshal.AllocCoTaskMem(sizeof(int));
            try
            {
                while (true)
                {
                    stream.Read(buf, buf.Length, pcbRead);
                    var read = Marshal.ReadInt32(pcbRead);
                    if (read <= 0) break;
                    if (ms.Length + read > MaxVirtualBytes) return null;
                    ms.Write(buf, 0, read);
                }
            }
            finally { Marshal.FreeCoTaskMem(pcbRead); }
            return ms.ToArray();
        }
        finally { Marshal.ReleaseComObject(obj); }
    }

    static byte[]? ReadHGlobal(IntPtr hGlobal)
    {
        var size = (long)GlobalSize(hGlobal);
        if (size <= 0 || size > MaxVirtualBytes) return null;
        var ptr = GlobalLock(hGlobal);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(ptr, bytes, 0, (int)size);
            return bytes;
        }
        finally { GlobalUnlock(hGlobal); }
    }

    internal static string? ExtractUrl(System.Windows.IDataObject data)
    {
        if (ReadUrlFormat(data, "UniformResourceLocatorW", Encoding.Unicode) is { } urlW) return urlW;
        if (ReadUrlFormat(data, "UniformResourceLocator", Encoding.UTF8) is { } urlA) return urlA;
        if (ReadUrlFormat(data, "text/x-moz-url", Encoding.Unicode) is { } moz) return moz;
        if (data.GetDataPresent(DataFormats.UnicodeText)
            && data.GetData(DataFormats.UnicodeText) is string ut)
        {
            var trimmed = ut.Trim();
            if (SendRules.IsSendableUrl(trimmed)) return trimmed;
        }
        if (data.GetDataPresent(DataFormats.Text)
            && data.GetData(DataFormats.Text) is string t)
        {
            var trimmed = t.Trim();
            if (SendRules.IsSendableUrl(trimmed)) return trimmed;
        }
        return null;
    }

    static string? ReadUrlFormat(System.Windows.IDataObject data, string format, Encoding encoding)
    {
        if (!data.GetDataPresent(format)) return null;
        var raw = data.GetData(format);
        string? text = raw as string;
        if (text is null && ReadSmallBytes(raw, 64 * 1024) is { Length: > 0 } bytes)
        {
            // text/x-moz-url is UTF-16LE on Windows, but fall back to UTF-8 if no NUL bytes appear.
            var enc = encoding == Encoding.Unicode && !bytes.Contains((byte)0) ? Encoding.UTF8 : encoding;
            text = enc.GetString(bytes);
        }
        if (string.IsNullOrWhiteSpace(text)) return null;
        var nul = text.IndexOf('\0');
        if (nul >= 0) text = text[..nul];
        var nl = text.IndexOfAny(['\r', '\n']);
        if (nl >= 0) text = text[..nl];
        text = text.Trim();
        return SendRules.IsSendableUrl(text) ? text : null;
    }

    static byte[]? ReadSmallBytes(object? raw, long maxBytes)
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

    public static int SelfTest()
    {
        static MemoryStream DescriptorStream(params (string Name, uint Attrs)[] entries)
        {
            var buf = new byte[4 + entries.Length * DescriptorSize];
            BitConverter.TryWriteBytes(buf.AsSpan(0, 4), entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                var off = 4 + i * DescriptorSize;
                BitConverter.TryWriteBytes(buf.AsSpan(off + AttrOffset, 4), entries[i].Attrs);
                var nameBytes = Encoding.Unicode.GetBytes(entries[i].Name);
                Array.Copy(nameBytes, 0, buf, off + NameOffset, Math.Min(nameBytes.Length, NameBytes - 2));
            }
            return new MemoryStream(buf);
        }

        // 1. Edge/Chrome UniformResourceLocatorW (UTF-16LE MemoryStream) + repeated CanDrop calls.
        var urlObj = new DataObject();
        urlObj.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes("https://www.apple.com/\0")));
        if (!CanDrop(urlObj) || !CanDrop(urlObj)) throw new Exception("UniformResourceLocatorW CanDrop failed");
        var u1 = ExtractDropped(urlObj);
        if (u1.Length != 1 || u1[0] != "https://www.apple.com/") throw new Exception("UniformResourceLocatorW extract failed");

        // 2. Firefox text/x-moz-url ("url\ntitle").
        var mozObj = new DataObject();
        mozObj.SetData("text/x-moz-url", new MemoryStream(Encoding.Unicode.GetBytes("https://example.org/a\nExample Title\0")));
        var u2 = ExtractDropped(mozObj);
        if (u2.Length != 1 || u2[0] != "https://example.org/a") throw new Exception("text/x-moz-url extract failed");

        // 3. Address-bar drag: virtual .url shortcut is skipped so native URL wins.
        var shortcutObj = new DataObject();
        shortcutObj.SetData("FileGroupDescriptorW", DescriptorStream(("Apple.url", 0)));
        shortcutObj.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes("https://www.apple.com\0")));
        if (!CanDrop(shortcutObj)) throw new Exception("virtual .url + URL CanDrop failed");
        var u3 = ExtractDropped(shortcutObj);
        if (u3.Length != 1 || u3[0] != "https://www.apple.com") throw new Exception("virtual .url should fall through to native URL");

        // 4. Dragged webpage image: virtual PNG bytes extracted to temp file instead of URL.
        var fakePng = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
        var imgObj = new DataObject();
        imgObj.SetData("FileGroupDescriptorW", DescriptorStream(("photo", 0)));
        imgObj.SetData("FileContents", new MemoryStream(fakePng));
        imgObj.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes("https://cdn.example.com/photo\0")));
        if (!CanDrop(imgObj)) throw new Exception("virtual image CanDrop failed");
        var u4 = ExtractDropped(imgObj);
        if (u4.Length != 1 || !File.Exists(u4[0]) || !u4[0].EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new Exception("virtual image extraction failed");
        try
        {
            if (!File.ReadAllBytes(u4[0]).SequenceEqual(fakePng)) throw new Exception("virtual image bytes mismatch");
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(u4[0])!, true); } catch (Exception) { }
        }

        // 5. Reject non-http(s) URLs.
        var badObj = new DataObject();
        badObj.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes("edge://settings\0")));
        if (CanDrop(badObj) || ExtractDropped(badObj).Length != 0) throw new Exception("edge:// URL should be rejected");

        Console.WriteLine("PASS DropData self-test (UniformResourceLocatorW, text/x-moz-url, .url skip, virtual cached image, non-http rejection)");
        return 0;
    }
}

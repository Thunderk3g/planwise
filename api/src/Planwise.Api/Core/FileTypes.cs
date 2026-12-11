using System.IO.Compression;
using System.Text;

namespace Planwise.Core;

/// <summary>
/// Upload type detection from file contents (architecture.md 4.4, D12).
///
/// Only these types are accepted: PNG, JPEG, GIF, WebP, PDF, plain text, CSV, DOCX, XLSX,
/// PPTX, ODT and ODS. The decision is made from the bytes, never from the name or the
/// browser's Content-Type. ZIP-based formats are opened: <c>[Content_Types].xml</c> marks
/// Office Open XML and the <c>mimetype</c> entry marks OpenDocument.
/// </summary>
public static class FileTypes
{
    public const int SniffBytes = 8192;

    public sealed record FileType(string Mime, string Extension, bool IsImage = false);

    public static readonly FileType Png = new("image/png", "png", true);
    public static readonly FileType Jpeg = new("image/jpeg", "jpg", true);
    public static readonly FileType Gif = new("image/gif", "gif", true);
    public static readonly FileType Webp = new("image/webp", "webp", true);
    public static readonly FileType Pdf = new("application/pdf", "pdf");
    public static readonly FileType TextPlain = new("text/plain; charset=utf-8", "txt");
    public static readonly FileType Csv = new("text/csv; charset=utf-8", "csv");
    public static readonly FileType Docx = new("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "docx");
    public static readonly FileType Xlsx = new("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "xlsx");
    public static readonly FileType Pptx = new("application/vnd.openxmlformats-officedocument.presentationml.presentation", "pptx");
    public static readonly FileType Odt = new("application/vnd.oasis.opendocument.text", "odt");
    public static readonly FileType Ods = new("application/vnd.oasis.opendocument.spreadsheet", "ods");

    private static readonly (string Prefix, FileType Kind)[] Ooxml = [("word/", Docx), ("xl/", Xlsx), ("ppt/", Pptx)];
    private static readonly Dictionary<string, FileType> Odf = new() { [Odt.Mime] = Odt, [Ods.Mime] = Ods };
    // Text that a browser could treat as markup is refused even with a .txt name.
    private static readonly string[] MarkupStarts = ["<!doctype", "<html", "<svg", "<?xml", "<script", "<head", "<body"];

    public sealed class UnsupportedFileException(string detected) : Exception(detected)
    {
        public string Detected { get; } = detected;
    }

    private static bool StartsWith(byte[] head, params byte[] prefix) =>
        head.Length >= prefix.Length && head.AsSpan(0, prefix.Length).SequenceEqual(prefix);

    private static FileType ZipType(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            var names = archive.Entries.Select(e => e.FullName).ToList();
            if (names.Contains("[Content_Types].xml"))
            {
                foreach (var (prefix, kind) in Ooxml)
                    if (names.Any(n => n.StartsWith(prefix, StringComparison.Ordinal))) return kind;
                throw new UnsupportedFileException("zip/ooxml-other");
            }
            var mimetype = archive.GetEntry("mimetype");
            if (mimetype is not null)
            {
                using var stream = mimetype.Open();
                var buffer = new byte[100];
                var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                var declared = Encoding.ASCII.GetString(buffer, 0, read).Trim();
                if (Odf.TryGetValue(declared, out var odf)) return odf;
                throw new UnsupportedFileException($"zip/odf:{declared}");
            }
        }
        catch (InvalidDataException) { throw new UnsupportedFileException("zip/broken"); }
        throw new UnsupportedFileException("zip");
    }

    private static FileType TextType(byte[] head, string filename)
    {
        var sample = StartsWith(head, 0xEF, 0xBB, 0xBF) ? head[3..] : head;
        if (Array.IndexOf(sample, (byte)0) >= 0) throw new UnsupportedFileException("binary");
        var decoder = new UTF8Encoding(false, throwOnInvalidBytes: true);
        try { decoder.GetString(sample); }
        catch (DecoderFallbackException ex)
        {
            // A multi-byte character may be cut at the end of the sample.
            if (ex.Index < sample.Length - 4) throw new UnsupportedFileException("text/not-utf8");
        }
        var text = Encoding.UTF8.GetString(sample).TrimStart().ToLowerInvariant();
        if (MarkupStarts.Any(m => text.StartsWith(m, StringComparison.Ordinal))) throw new UnsupportedFileException("text/markup");
        return filename.ToLowerInvariant().EndsWith(".csv", StringComparison.Ordinal) ? Csv : TextPlain;
    }

    public static FileType Detect(string path, string filename)
    {
        byte[] head;
        using (var stream = File.OpenRead(path))
        {
            head = new byte[SniffBytes];
            var read = stream.ReadAtLeast(head, SniffBytes, throwOnEndOfStream: false);
            head = head[..read];
        }
        if (head.Length == 0) throw new UnsupportedFileException("empty");
        if (StartsWith(head, 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A)) return Png;
        if (StartsWith(head, 0xFF, 0xD8, 0xFF)) return Jpeg;
        if (StartsWith(head, "GIF87a"u8.ToArray()) || StartsWith(head, "GIF89a"u8.ToArray())) return Gif;
        if (head.Length >= 12 && StartsWith(head, "RIFF"u8.ToArray()) && head.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return Webp;
        if (StartsWith(head, "%PDF-"u8.ToArray())) return Pdf;
        if (StartsWith(head, (byte)'P', (byte)'K', 3, 4)) return ZipType(path);
        return TextType(head, filename);
    }

    /// <summary>Python's str.isprintable() for one character.</summary>
    private static bool IsPrintable(Rune rune)
    {
        if (rune.Value == ' ') return true;
        return Rune.GetUnicodeCategory(rune) switch
        {
            System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.Surrogate or System.Globalization.UnicodeCategory.PrivateUse
                or System.Globalization.UnicodeCategory.OtherNotAssigned or System.Globalization.UnicodeCategory.LineSeparator
                or System.Globalization.UnicodeCategory.ParagraphSeparator or System.Globalization.UnicodeCategory.SpaceSeparator => false,
            _ => true,
        };
    }

    /// <summary>Keep the person's name for the download, but make the extension match the content.</summary>
    public static string SafeFilename(string name, FileType kind)
    {
        var kept = new StringBuilder();
        var count = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if (!IsPrintable(rune) || rune.Value is '/' or '\\' or '"') continue;
            kept.Append(rune.ToString());
        }
        var cleaned = kept.ToString().Trim(' ', '.');
        var limited = new StringBuilder();
        foreach (var rune in cleaned.EnumerateRunes())
        {
            if (count++ >= 150) break;
            limited.Append(rune.ToString());
        }
        cleaned = limited.ToString();
        if (cleaned.Length == 0) cleaned = "file";
        var dot = cleaned.LastIndexOf('.');
        var ext = dot >= 0 ? cleaned[(dot + 1)..].ToLowerInvariant() : "";
        var stem = dot >= 0 ? cleaned[..dot] : cleaned;
        var matches = ext == kind.Extension || (kind == Jpeg && ext == "jpeg");
        if (dot >= 0 && matches) return cleaned;
        return $"{(dot >= 0 ? stem : cleaned)}.{kind.Extension}";
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ChapterSearchPdf.Services;

/// <summary>Écrit un PDF page par page (faible RAM). V5 : espace colorimétrique correct (gris/CMJN) + métadonnées.</summary>
public sealed class StreamingPdfWriter : IDisposable
{
    private readonly FileStream _stream;
    private readonly Dictionary<int, long> _offsets = new();
    private readonly List<int> _pages = new();
    private int _nextObject = 4; // 1 Catalog, 2 Pages, 3 Info
    private bool _completed;
    private readonly string _title;

    public StreamingPdfWriter(string path, string title = "")
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _title = title;
        _stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.SequentialScan);
        WriteAscii("%PDF-1.4\n%âãÏÓ\n");
    }

    public int PageCount => _pages.Count;

    public void AddJpeg(ReadOnlySpan<byte> jpeg, int width, int height)
    {
        if (_completed) throw new InvalidOperationException("PDF terminé");
        if (width <= 0 || height <= 0 || jpeg.Length < 4) throw new InvalidDataException("Image invalide");

        int components = JpegComponents(jpeg);
        bool adobe = jpeg.Slice(0, Math.Min(jpeg.Length, 65536)).IndexOf("Adobe"u8) >= 0;
        string colorSpace = components switch { 1 => "/DeviceGray", 4 => adobe ? "/DeviceCMYK /Decode [1 0 1 0 1 0 1 0]" : "/DeviceCMYK", _ => "/DeviceRGB" };

        int img = _nextObject++, content = _nextObject++, page = _nextObject++;
        BeginObject(img);
        WriteAscii($"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace {colorSpace} /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
        _stream.Write(jpeg);
        WriteAscii("\nendstream\nendobj\n");

        string w = width.ToString(CultureInfo.InvariantCulture), h = height.ToString(CultureInfo.InvariantCulture);
        byte[] ops = Encoding.ASCII.GetBytes($"q\n{w} 0 0 {h} 0 0 cm\n/Im0 Do\nQ\n");
        BeginObject(content);
        WriteAscii($"<< /Length {ops.Length} >>\nstream\n");
        _stream.Write(ops);
        WriteAscii("endstream\nendobj\n");

        BeginObject(page);
        WriteAscii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << /XObject << /Im0 {img} 0 R >> >> /Contents {content} 0 R >>\nendobj\n");
        _pages.Add(page);
    }

    public void Complete()
    {
        if (_completed) return;
        if (_pages.Count == 0) throw new InvalidDataException("Aucune page PDF valide");
        BeginObject(2);
        WriteAscii($"<< /Type /Pages /Kids [{string.Join(" ", _pages.Select(p => $"{p} 0 R"))}] /Count {_pages.Count} >>\nendobj\n");
        BeginObject(1);
        WriteAscii("<< /Type /Catalog /Pages 2 0 R /PageLayout /SinglePage >>\nendobj\n");
        BeginObject(3);
        string date = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        WriteAscii($"<< /Title {PdfString(_title)} /Producer (Chapter Search PDF V5 - By Iarrhi) /CreationDate (D:{date}) >>\nendobj\n");

        long xref = _stream.Position;
        int last = _nextObject - 1;
        WriteAscii($"xref\n0 {last + 1}\n0000000000 65535 f \n");
        for (int i = 1; i <= last; i++)
            WriteAscii((_offsets.TryGetValue(i, out long off) ? off : 0).ToString("0000000000", CultureInfo.InvariantCulture) + " 00000 n \n");
        WriteAscii($"trailer\n<< /Size {last + 1} /Root 1 0 R /Info 3 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        _stream.Flush(true);
        _completed = true;
    }

    /// <summary>Lit le nombre de composantes dans le marqueur SOF du JPEG (1 = gris, 3 = RVB, 4 = CMJN).</summary>
    private static int JpegComponents(ReadOnlySpan<byte> j)
    {
        int i = 2;
        while (i + 9 < j.Length)
        {
            if (j[i] != 0xFF) { i++; continue; }
            byte m = j[i + 1];
            if (m == 0xFF) { i++; continue; }
            if (m == 0xD8 || m == 0x01 || (m >= 0xD0 && m <= 0xD7)) { i += 2; continue; }
            int len = (j[i + 2] << 8) | j[i + 3];
            bool sof = m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC;
            if (sof) return j[i + 9];
            if (len < 2) break;
            i += 2 + len;
        }
        return 3;
    }

    private static string PdfString(string s)
    {
        // UTF-16BE avec BOM : accents et caractères spéciaux corrects dans les lecteurs PDF
        var bytes = Encoding.BigEndianUnicode.GetBytes(s ?? "");
        var sb = new StringBuilder("<FEFF");
        foreach (byte b in bytes) sb.Append(b.ToString("X2"));
        return sb.Append('>').ToString();
    }

    private void BeginObject(int n)
    {
        _offsets[n] = _stream.Position;
        WriteAscii($"{n} 0 obj\n");
    }

    private void WriteAscii(string text)
    {
        byte[] b = Encoding.Latin1.GetBytes(text);
        _stream.Write(b, 0, b.Length);
    }

    public void Dispose() => _stream.Dispose();
}

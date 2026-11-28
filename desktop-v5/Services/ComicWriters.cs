using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;

namespace ChapterSearchPdf.Services;

/// <summary>Écriture CBZ (archive d'images + ComicInfo.xml) et EPUB 3 à mise en page fixe.</summary>
public static class ComicWriters
{
    public sealed record Page(string File, int Width, int Height);

    public static void WriteCbz(IReadOnlyList<Page> pages, string path, string series, string title, double? number)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        for (int i = 0; i < pages.Count; i++)
        {
            var e = zip.CreateEntry($"{i + 1:D4}.jpg", CompressionLevel.NoCompression);
            using var s = e.Open();
            using var src = File.OpenRead(pages[i].File);
            src.CopyTo(s);
        }
        var info = zip.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal);
        using var w = new StreamWriter(info.Open(), new UTF8Encoding(false));
        w.Write($"""
<?xml version="1.0" encoding="utf-8"?>
<ComicInfo xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
  <Title>{X(title)}</Title>
  <Series>{X(series)}</Series>
  <Number>{(number is double n && n > 0 ? n.ToString("g", CultureInfo.InvariantCulture) : "")}</Number>
  <PageCount>{pages.Count}</PageCount>
  <LanguageISO>fr</LanguageISO>
  <Notes>Chapter Search PDF V5 - By Iarrhi</Notes>
</ComicInfo>
""");
    }

    public static void WriteEpub(IReadOnlyList<Page> pages, string path, string series, string title)
    {
        string fullTitle = $"{series} - {title}";
        string id = "urn:uuid:" + Guid.NewGuid();
        string modified = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        int w0 = pages.Count > 0 ? pages[0].Width : 800, h0 = pages.Count > 0 ? pages[0].Height : 1200;

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        // « mimetype » doit être la 1re entrée, non compressée
        Text(zip, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        Text(zip, "META-INF/container.xml", """
<?xml version="1.0" encoding="UTF-8"?>
<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
</container>
""");

        var manifest = new StringBuilder();
        var spine = new StringBuilder();
        for (int i = 0; i < pages.Count; i++)
        {
            var p = pages[i];
            string n = (i + 1).ToString("D4");
            var img = zip.CreateEntry($"OEBPS/img/{n}.jpg", CompressionLevel.NoCompression);
            using (var s = img.Open()) using (var src = File.OpenRead(p.File)) src.CopyTo(s);
            Text(zip, $"OEBPS/p{n}.xhtml", $"""
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE html>
<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="fr">
<head><meta charset="UTF-8"/><title>{X(fullTitle)} - {i + 1}</title>
<meta name="viewport" content="width={p.Width}, height={p.Height}"/>
<style>html,body{"{"}margin:0;padding:0{"}"} img{"{"}display:block;width:{p.Width}px;height:{p.Height}px{"}"}</style></head>
<body><img src="img/{n}.jpg" alt="Page {i + 1}"/></body>
</html>
""");
            manifest.Append($"    <item id=\"i{n}\" href=\"img/{n}.jpg\" media-type=\"image/jpeg\"{(i == 0 ? " properties=\"cover-image\"" : "")}/>\n");
            manifest.Append($"    <item id=\"p{n}\" href=\"p{n}.xhtml\" media-type=\"application/xhtml+xml\"/>\n");
            spine.Append($"    <itemref idref=\"p{n}\"/>\n");
        }

        Text(zip, "OEBPS/nav.xhtml", $"""
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE html>
<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="fr">
<head><meta charset="UTF-8"/><title>{X(fullTitle)}</title></head>
<body><nav epub:type="toc" id="toc"><ol><li><a href="p0001.xhtml">{X(title)}</a></li></ol></nav></body>
</html>
""");
        Text(zip, "OEBPS/content.opf", $"""
<?xml version="1.0" encoding="UTF-8"?>
<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="bookid" xml:lang="fr">
  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
    <dc:identifier id="bookid">{id}</dc:identifier>
    <dc:title>{X(fullTitle)}</dc:title>
    <dc:language>fr</dc:language>
    <dc:creator>{X(series)}</dc:creator>
    <meta property="dcterms:modified">{modified}</meta>
    <meta property="rendition:layout">pre-paginated</meta>
    <meta property="rendition:spread">none</meta>
    <meta name="original-resolution" content="{w0}x{h0}"/>
  </metadata>
  <manifest>
    <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
{manifest}  </manifest>
  <spine>
{spine}  </spine>
</package>
""");
    }

    private static void Text(ZipArchive zip, string name, string content, CompressionLevel level = CompressionLevel.Optimal)
    {
        var e = zip.CreateEntry(name, level);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    private static string X(string s) => SecurityElement.Escape(s ?? "") ?? "";
}

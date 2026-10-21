using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AcademicPerformance.Domain.Interfaces;

namespace AcademicPerformance.Infrastructure.Services;

/// <summary>
/// Pulls plain text out of Office Open XML files with the built-in zip and XML APIs.
/// Output follows the viewer's conventions: paragraphs separated by a blank line; for .pptx each
/// paragraph is one slide whose first line is the title and the remaining lines are "• bullet" points.
/// PDF text extraction is not supported (PDFs are shown in the browser's own viewer instead).
/// </summary>
public class DocumentTextExtractor : IDocumentTextExtractor
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";

    public string Extract(string fileName, byte[] data)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            return Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".docx" => ExtractDocx(zip),
                ".pptx" => ExtractPptx(zip),
                _ => ""
            };
        }
        catch (Exception e) when (e is InvalidDataException or XmlException or IOException)
        {
            return ""; // corrupt or not really an Office file; the original is still downloadable
        }
    }

    private static string ExtractDocx(ZipArchive zip)
    {
        var entry = zip.GetEntry("word/document.xml");
        if (entry == null) return "";
        var doc = Load(entry);
        var paragraphs = doc.Descendants(W + "p")
            .Select(p => string.Concat(p.Descendants(W + "t").Select(t => t.Value)).Trim())
            .Where(t => t.Length > 0);
        return string.Join("\n\n", paragraphs);
    }

    private static string ExtractPptx(ZipArchive zip)
    {
        var slides = zip.Entries
            .Select(e => (e, m: Regex.Match(e.FullName, @"^ppt/slides/slide(\d+)\.xml$")))
            .Where(x => x.m.Success)
            .OrderBy(x => int.Parse(x.m.Groups[1].Value))
            .Select(x => x.e);

        var result = new List<string>();
        foreach (var entry in slides)
        {
            var doc = Load(entry);
            string? title = null;
            var lines = new List<string>();
            foreach (var shape in doc.Descendants(P + "sp"))
            {
                var phType = shape.Descendants(P + "ph").FirstOrDefault()?.Attribute("type")?.Value;
                var paras = shape.Descendants(A + "p")
                    .Select(p => string.Concat(p.Descendants(A + "t").Select(t => t.Value)).Trim())
                    .Where(t => t.Length > 0).ToList();
                if (paras.Count == 0) continue;
                if (title == null && phType is "title" or "ctrTitle") title = string.Join(" ", paras);
                else lines.AddRange(paras);
            }
            if (title == null && lines.Count > 0) { title = lines[0]; lines.RemoveAt(0); }
            if (title == null) continue;
            result.Add(title + string.Concat(lines.Select(l => "\n• " + l)));
        }
        return string.Join("\n\n", result);
    }

    private static XDocument Load(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        return XDocument.Load(s);
    }
}

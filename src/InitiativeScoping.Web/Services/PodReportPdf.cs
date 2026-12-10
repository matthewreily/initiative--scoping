using InitiativeScoping.Web.Models;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace InitiativeScoping.Web.Services;

public static class PodReportPdf
{
    static PodReportPdf() => GlobalFontSettings.FontResolver = new ReportFontResolver();

    public static byte[] Create(PodReportsModel model, bool condensed)
    {
        var document = new Document();
        document.Info.Title = condensed ? "Condensed pod report" : "Pods directory";
        document.Info.Subject = $"Name/BU filter: {(model.Filter.Length == 0 ? "All" : model.Filter)} | {model.Pods.Count} active pod(s)";
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = "Noto Sans";
        normal.Font.Size = 9;
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(5);
        var heading = document.Styles[StyleNames.Heading1]!;
        heading.Font.Name = "Noto Sans";
        heading.Font.Size = 14;
        heading.Font.Bold = true;
        heading.Font.Color = Colors.DarkSlateBlue;
        heading.ParagraphFormat.SpaceBefore = Unit.FromPoint(14);
        heading.ParagraphFormat.SpaceAfter = Unit.FromPoint(6);
        heading.ParagraphFormat.KeepWithNext = true;

        var section = document.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.TopMargin = Unit.FromCentimeter(1.7);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(1.7);
        section.PageSetup.LeftMargin = Unit.FromCentimeter(1.8);
        section.PageSetup.RightMargin = Unit.FromCentimeter(1.8);
        var title = section.AddParagraph(document.Info.Title);
        title.Format.Font.Size = 22;
        title.Format.Font.Bold = true;
        title.Format.KeepWithNext = true;
        section.AddParagraph(document.Info.Subject);
        if (condensed) section.AddParagraph("Counts include active people only, regardless of membership percentage.");
        if (model.Pods.Count == 0) section.AddParagraph("No pods match the filter.");

        foreach (var pod in model.Pods)
        {
            section.AddParagraph(pod.Name, StyleNames.Heading1);
            Line(section, "Business unit", pod.BusinessUnit);
            Line(section, "Scrum master", pod.ScrumMaster);
            Line(section, "Product manager", pod.ProductManager);
            Line(section, "Engineering leader", pod.EngineeringLeader);
            if (condensed)
            {
                Line(section, "Active members", pod.ActiveMemberCount.ToString());
                Line(section, "By resource type", string.Join("; ", pod.ResourceTypes.Select(c => $"{c.Name}: {c.Count}")));
                Line(section, "By resourcing class", string.Join("; ", pod.ResourcingClasses.Select(c => $"{c.Name}: {c.Count}")));
            }
            else
            {
                Line(section, "Members", pod.Members.Count == 0 ? "None" : string.Empty);
                foreach (var member in pod.Members)
                    section.AddParagraph($"{member.Name} ({member.ResourceType}) — {member.Percent:0.##}%");
            }
            if (pod.Platforms.Count == 0) Line(section, "Platforms", "None");
            foreach (var platform in pod.Platforms)
                Line(section, $"Platform: {platform.Name}", platform.Applications.Count == 0 ? "No applications" : string.Join("; ", platform.Applications));
            Line(section, "Standalone applications", pod.StandaloneApplications.Count == 0 ? "None" : string.Join("; ", pod.StandaloneApplications));
        }

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Alignment = ParagraphAlignment.Right;
        footer.Format.Font.Size = 8;
        footer.AddText("Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();
        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var stream = new MemoryStream();
        renderer.PdfDocument.Save(stream, false);
        return stream.ToArray();
    }

    private static void Line(Section section, string label, string value)
    {
        var paragraph = section.AddParagraph();
        paragraph.AddFormattedText(label + ": ", TextFormat.Bold);
        paragraph.AddText(value);
    }

    private sealed class ReportFontResolver : IFontResolver
    {
        public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) => new(bold ? "Bold" : "Regular");

        public byte[] GetFont(string faceName)
        {
            using var stream = typeof(PodReportPdf).Assembly.GetManifestResourceStream($"InitiativeScoping.Web.Services.Fonts.NotoSans-{faceName}.ttf")!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }
}

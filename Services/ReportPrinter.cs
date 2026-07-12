using System.Text;

namespace CvSU.Ais.Desktop.Services;

/// <summary>
/// Renders a COA-style financial report to a self-contained, print-ready HTML document and opens
/// it in the system browser, where the user prints (or "Save as PDF"). MAUI's unpackaged WinUI
/// head has no native print API, so the RFC-friendly path is to emit HTML and let the browser's
/// own print pipeline handle pagination, headers and PDF export.
///
/// The layout mirrors the GAM/COA registry print forms: an agency masthead, the report title +
/// fund/fiscal-year context, the data table with right-aligned peso columns and a bold total row,
/// and a three-signatory certification block (Prepared / Certified Correct / Approved).
/// </summary>
public sealed class ReportPrinter(Session session)
{
    private const string AgencyName = "CAVITE STATE UNIVERSITY";
    private const string AgencySub = "Don Severino delas Alas Campus, Indang, Cavite";

    /// <summary>A column definition for a printed table.</summary>
    public sealed record Column(string Header, bool Numeric = false);

    /// <summary>One signatory cell of the certification block (e.g. "Certified Correct:" over a
    /// signature line, with the role beneath).</summary>
    public sealed record Signatory(string Action, string Name, string Role);

    /// <summary>A report ready to print: title, subtitle, columns, body rows and an optional
    /// bold total row. Each row/total is an array of pre-formatted cell strings matching
    /// <paramref name="Columns"/>. <paramref name="GroupHeaders"/> render an optional second
    /// header band above the columns (COA grouped headers like APPROPRIATIONS spanning 3 cols).
    /// <paramref name="AppendixLabel"/> is the GAM appendix tag (e.g. "Appendix 9B"); when set,
    /// the report renders the official entity/fund-cluster/MFO-PAP/legal-basis header block.</summary>
    public sealed record Report(
        string Code,
        string Title,
        string? Subtitle,
        int FiscalYear,
        IReadOnlyList<Column> Columns,
        IReadOnlyList<string[]> Rows,
        string[]? Total = null,
        IReadOnlyList<(string Label, int Span)>? GroupHeaders = null,
        string? AppendixLabel = null,
        IReadOnlyList<(string Label, string Span)>? MetaLines = null);

    /// <summary>The standard COA certification block (Budget &amp; Accountability Reports):
    /// "Certified Correct:" by the Budget Officer, "Approved By:" the Head of Agency.</summary>
    private IReadOnlyList<Signatory> DefaultSignatories =>
    [
        new("Prepared By", string.IsNullOrWhiteSpace(session.User) ? "" : session.User, "Budget / Accounting Staff"),
        new("Certified Correct", "", "Budget Officer"),
        new("Approved By", "", "Head of Agency"),
    ];

    /// <summary>Build the COA-formatted HTML for one or more report sections (so a registry
    /// split into PS/MOOE/CO/FE sub-registries shows as one document) and open it in the in-app
    /// report viewer — never a browser redirect. The viewer prints via the OS print dialog.</summary>
    public Task PrintAsync(string documentTitle, params Report[] reports) =>
        PrintAsync(documentTitle, reports, null);

    public async Task PrintAsync(string documentTitle, IReadOnlyList<Report> reports,
        IReadOnlyList<Signatory>? signatories = null)
    {
        var html = BuildHtml(documentTitle, reports, signatories ?? DefaultSignatories);
        Views.ReportViewState.Html = html;
        Views.ReportViewState.Title = documentTitle;
        await Nav.GoAsync("reportpreview");
    }

    /// <summary>For reports whose layout is too bespoke for the generic <see cref="Report"/> model
    /// (e.g. FAR No. 4's three-level 27-column header). Wraps caller-supplied <paramref name="bodyHtml"/>
    /// (appendix tag + title + meta + the full table, using the same <c>data</c>/<c>meta</c> CSS
    /// classes) in the official letterhead + certification chrome.</summary>
    public async Task PrintCustomAsync(string documentTitle, string bodyHtml,
        IReadOnlyList<Signatory> signatories, PaperSize paper = PaperSize.A4Landscape,
        string? bodyClass = null)
    {
        var sb = new StringBuilder();
        AppendDocumentHead(sb, documentTitle, paper, bodyClass);
        // Keep the whole custom document (table + summary + signatures) together on one page.
        sb.Append("<div class=\"section keep\">").Append(bodyHtml);
        AppendSignatories(sb, signatories);
        sb.Append("</div>");
        AppendFooter(sb);
        Views.ReportViewState.Html = sb.ToString();
        Views.ReportViewState.Title = documentTitle;
        await Nav.GoAsync("reportpreview");
    }

    /// <summary>The printed page geometry. A4 landscape suits the standard registries; the wide
    /// 27-column FAR No. 4 uses Legal/Folio (8.5"×13") landscape so the table is not clipped.</summary>
    public enum PaperSize { A4Landscape, LegalLandscape }

    private static string PageRule(PaperSize size) => size switch
    {
        // A named size the print driver recognises (Legal = 8.5"×14"), so the dialog selects the
        // right tray instead of reflowing onto A4/Letter. The whole form fits one Legal-landscape page.
        PaperSize.LegalLandscape => "@page { size: legal landscape; margin: 7mm; }",
        _ => "@page { size: A4 landscape; margin: 13mm 14mm 16mm; }",
    };

    /// <summary>Emits the document <c>&lt;head&gt;</c> + official letterhead (shared by the generic
    /// and custom builders). <paramref name="paper"/> selects the printed page geometry.</summary>
    private void AppendDocumentHead(StringBuilder sb, string documentTitle,
        PaperSize paper = PaperSize.A4Landscape, string? bodyClass = null)
    {
        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>")
          .Append(Esc(documentTitle))
          .Append("</title><style>").Append(PageRule(paper)).Append(DocumentCss).Append("</style></head>")
          .Append("<body").Append(string.IsNullOrEmpty(bodyClass) ? "" : $" class=\"{bodyClass}\"").Append('>');
        sb.Append("<div class=\"letterhead\">")
          .Append("<div class=\"republic\">Republic of the Philippines</div>")
          .Append("<div><span class=\"seal\">CvSU</span>")
          .Append("<span style=\"display:inline-block;vertical-align:middle\">")
          .Append("<span class=\"agency\">").Append(AgencyName).Append("</span><br>")
          .Append("<span class=\"campus\">").Append(AgencySub).Append("</span></span></div>")
          .Append("<div class=\"ribbon\"></div></div>");
    }

    private void AppendSignatories(StringBuilder sb, IReadOnlyList<Signatory> signatories)
    {
        sb.Append("<div class=\"sigs\">");
        foreach (var s in signatories)
            sb.Append(Sig(s.Action, string.IsNullOrWhiteSpace(s.Name) ? "&nbsp;" : Esc(s.Name), s.Role));
        sb.Append("</div>");
    }

    private static void AppendFooter(StringBuilder sb)
    {
        sb.Append("<div class=\"printed\">Generated ")
          .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm"))
          .Append(" · CvSU AIS</div></body></html>");
    }

    private string BuildHtml(string documentTitle, IReadOnlyList<Report> reports,
        IReadOnlyList<Signatory> signatories)
    {
        var sb = new StringBuilder();
        AppendDocumentHead(sb, documentTitle);
        foreach (var r in reports)
            AppendReport(sb, r);
        AppendSignatories(sb, signatories);
        AppendFooter(sb);
        return sb.ToString();
    }

    private const string DocumentCss = """
              * { box-sizing: border-box; }
              body { font-family: 'Cambria', 'Georgia', 'Times New Roman', serif; color: #1a1a1a; font-size: 11px; margin: 0; }

              /* ── Official letterhead ── */
              .letterhead { text-align: center; padding-bottom: 8px; border-bottom: 2px solid #14213d; margin-bottom: 4px; }
              .letterhead .republic { font-size: 10.5px; font-style: italic; color: #333; }
              .letterhead .agency { font-size: 17px; font-weight: 700; letter-spacing: .8px; color: #14213d; margin-top: 1px; }
              .letterhead .campus { font-size: 10px; color: #444; }
              .letterhead .seal {
                  display: inline-block; width: 46px; height: 46px; border-radius: 50%;
                  border: 1.5px solid #14213d; color: #14213d; font-weight: 700; font-size: 9px;
                  line-height: 46px; vertical-align: middle; margin: 0 14px;
              }
              .letterhead .ribbon { height: 2px; background: #c5a253; width: 90px; margin: 5px auto 0; }

              .appendix { text-align: right; font-style: italic; font-size: 10px; color: #555; margin: 4px 0 -10px; }
              .report-title { text-align: center; margin: 16px 0 3px; }
              .report-title .code { font-size: 12px; font-weight: 700; color: #14213d; letter-spacing: .5px; }
              .report-title .name { font-size: 13px; font-weight: 700; text-transform: uppercase; letter-spacing: .6px; color: #14213d; }
              .report-title .ctx { font-size: 10.5px; color: #444; margin-top: 2px; font-style: italic; }

              table.meta { width: 100%; border-collapse: collapse; margin: 12px 0 4px; }
              table.meta td { border: none; padding: 2px 4px; font-size: 10.5px; }
              table.meta td.ml { width: 110px; color: #333; font-weight: 600; }
              table.meta td.mv { border-bottom: 1px dotted #777; min-width: 120px; }

              /* ── Data table ── */
              table.data { width: 100%; border-collapse: collapse; margin-top: 10px; }
              table.data th, table.data td { border: 0.75px solid #5b6b7f; padding: 5px 8px; }
              table.data thead th {
                  background: #14213d; color: #fff; font-size: 9.5px; font-weight: 700;
                  text-transform: uppercase; letter-spacing: .4px; text-align: center;
                  font-family: 'Segoe UI', Arial, sans-serif;
              }
              table.data tbody td { font-size: 11px; font-family: 'Segoe UI', Arial, sans-serif; }
              table.data tbody tr:nth-child(even) td { background: #f4f6f9; }
              table.data td.num, table.data th.num { text-align: right; font-variant-numeric: tabular-nums; }
              table.data tr.total td {
                  font-weight: 700; background: #e8edf4; border-top: 2px solid #14213d;
                  color: #14213d;
              }
              .empty td { text-align: center; color: #888; font-style: italic; }

              .section { margin-bottom: 22px; }
              /* Generic small reports stay together; the wide FAR-4 section may flow across pages. */
              .section.keep { page-break-inside: avoid; }
              /* Never split a row across a page; repeat the header on continuation pages. */
              table.data tr { page-break-inside: avoid; }
              table.data thead { display: table-header-group; }
              table.data tfoot { display: table-footer-group; }

              /* ── Certification block ── */
              .sigs { display: flex; justify-content: space-between; margin-top: 40px; gap: 28px; }
              .sig { flex: 1; text-align: center; font-size: 10.5px; }
              .sig .action { font-style: italic; color: #333; }
              .sig .line { border-top: 1px solid #1a1a1a; margin: 32px 10px 4px; }
              .sig .name { font-weight: 700; text-transform: uppercase; font-size: 11px; min-height: 13px; }
              .sig .role { color: #444; font-size: 9.5px; }
              .printed { margin-top: 14px; font-size: 8.5px; color: #999; text-align: right; border-top: 1px solid #ddd; padding-top: 4px; }
              /* FAR-4 dense layout — fit all 27 columns + summary + signatures on ONE page. */
              .far4-page .letterhead { padding-bottom: 4px; margin-bottom: 2px; }
              .far4-page .letterhead .agency { font-size: 14px; }
              .far4-page .letterhead .seal { width: 36px; height: 36px; line-height: 36px; }
              .far4-page .appendix { margin: 2px 0 -8px; }
              .far4-page .report-title { margin: 6px 0 2px; }
              .far4-page .report-title .name { font-size: 11px; }
              .far4-page .report-title .code { font-size: 10px; }
              .far4-page .report-title .ctx { font-size: 9px; }
              .far4-page table.meta { margin: 4px 0 1px; }
              .far4-page table.meta td { padding: 0 4px; font-size: 8.5px; line-height: 1.15; }
              .far4-page .footnote { margin-top: 1px; font-size: 7px; }
              table.far4 { table-layout: fixed; width: 100%; margin-top: 4px; }
              table.far4 td, table.far4 th { padding: 1px 2px; font-size: 6.5px; overflow: hidden; line-height: 1.05; }
              table.far4 td.num, table.far4 th.num { font-size: 6px; white-space: nowrap; }
              table.far4 .lbl { width: 11%; word-break: break-word; text-align:left; }
              table.far4 .grp { background:#2a3a55; }
              table.far4 .sub { background:#3a4a66; }
              table.far4 .indent1 { padding-left:8px; }
              table.far4 .indent2 { padding-left:14px; }
              table.far4 .rowtot td { font-weight:700; background:#e8edf4; color:#14213d; }
              /* Ensure the navy header band actually prints (Chromium/Edge). */
              table.data thead th, table.far4 .grp, table.far4 .sub, table.data tr.total td,
              table.far4 .rowtot td, table.summary-t tr.tot td {
                  -webkit-print-color-adjust: exact; print-color-adjust: exact;
              }
              .summary { margin-top:8px; }
              .summary h4 { font-size:9px; color:#14213d; margin:0 0 2px; letter-spacing:.4px; }
              table.summary-t { width:48%; border-collapse:collapse; }
              table.summary-t td { border:0.75px solid #5b6b7f; padding:1px 6px; font-size:7.5px; line-height:1.1; font-family:'Segoe UI',Arial,sans-serif; }
              table.summary-t td.num { text-align:right; font-variant-numeric:tabular-nums; }
              table.summary-t tr.tot td { font-weight:700; background:#e8edf4; color:#14213d; }
              .far4-page .sigs { margin-top: 16px; }
              .far4-page .sig .line { margin: 22px 10px 3px; }
              .footnote { font-size:8.5px; font-style:italic; color:#555; margin-top:6px; }
              @media print { .noprint { display: none; } }
            """;

    private static void AppendReport(StringBuilder sb, Report r)
    {
        sb.Append("<div class=\"section keep\">");

        // GAM appendix tag, right-aligned above the title (as on the official forms).
        if (!string.IsNullOrWhiteSpace(r.AppendixLabel))
            sb.Append("<div class=\"appendix\">").Append(Esc(r.AppendixLabel)).Append("</div>");

        sb.Append("<div class=\"report-title\">");
        if (!string.IsNullOrWhiteSpace(r.Code))
            sb.Append("<div class=\"code\">").Append(Esc(r.Code)).Append("</div>");
        sb.Append("<div class=\"name\">").Append(Esc(r.Title)).Append("</div>");
        if (!string.IsNullOrWhiteSpace(r.Subtitle))
            sb.Append("<div class=\"ctx\">").Append(Esc(r.Subtitle)).Append("</div>");
        // Add the period line only when the subtitle hasn't already stated the period
        // (e.g. FAR No. 4 carries "For the month of …", so don't also print "For the Year").
        if (r.Subtitle is null || !r.Subtitle.Contains("For the", StringComparison.OrdinalIgnoreCase))
            sb.Append("<div class=\"ctx\">For the Year ").Append(r.FiscalYear).Append("</div>");
        sb.Append("</div>");

        // Official entity/fund-cluster meta block (Entity Name / Fund Cluster / MFO-PAP / Legal Basis).
        if (r.MetaLines is { Count: > 0 })
        {
            sb.Append("<table class=\"meta\"><tbody>");
            foreach (var (label, value) in r.MetaLines)
                sb.Append("<tr><td class=\"ml\">").Append(Esc(label)).Append("</td><td class=\"mv\">")
                  .Append(Esc(value)).Append("</td></tr>");
            sb.Append("</tbody></table>");
        }

        sb.Append("<table class=\"data\"><thead>");
        if (r.GroupHeaders is { Count: > 0 })
        {
            // Top band: a group with span>1 OR a non-empty label heads its column(s); a single
            // empty-labelled group is the column's own header pulled up to span both header rows
            // (rowspan=2) — the standard COA two-row header where most columns aren't grouped.
            var colIndex = 0;
            sb.Append("<tr>");
            foreach (var (label, span) in r.GroupHeaders)
            {
                if (span == 1 && string.IsNullOrEmpty(label))
                {
                    var c = r.Columns[colIndex];
                    sb.Append("<th rowspan=\"2\"").Append(c.Numeric ? " class=\"num\"" : "")
                      .Append(" style=\"vertical-align:middle\">").Append(Esc(c.Header)).Append("</th>");
                }
                else
                {
                    sb.Append("<th colspan=\"").Append(span).Append("\" style=\"text-align:center\">")
                      .Append(Esc(label)).Append("</th>");
                }
                colIndex += span;
            }
            sb.Append("</tr>");

            // Second row: only the sub-columns under a real (multi-span or labelled) group.
            sb.Append("<tr>");
            colIndex = 0;
            foreach (var (label, span) in r.GroupHeaders)
            {
                if (!(span == 1 && string.IsNullOrEmpty(label)))
                    for (var k = 0; k < span; k++)
                    {
                        var c = r.Columns[colIndex + k];
                        sb.Append("<th").Append(c.Numeric ? " class=\"num\"" : "").Append('>')
                          .Append(Esc(c.Header)).Append("</th>");
                    }
                colIndex += span;
            }
            sb.Append("</tr></thead><tbody>");
            AppendBody(sb, r);
            return;
        }
        sb.Append("<tr>");
        foreach (var c in r.Columns)
            sb.Append("<th").Append(c.Numeric ? " class=\"num\"" : "").Append('>').Append(Esc(c.Header)).Append("</th>");
        sb.Append("</tr></thead><tbody>");
        AppendBody(sb, r);
    }

    /// <summary>Renders the body rows + optional bold total row, then closes the table/section.</summary>
    private static void AppendBody(StringBuilder sb, Report r)
    {
        if (r.Rows.Count == 0)
            sb.Append("<tr class=\"empty\"><td colspan=\"").Append(r.Columns.Count).Append("\">No data for this year.</td></tr>");

        foreach (var row in r.Rows)
        {
            sb.Append("<tr>");
            for (var i = 0; i < r.Columns.Count; i++)
            {
                var numeric = r.Columns[i].Numeric;
                sb.Append("<td").Append(numeric ? " class=\"num\"" : "").Append('>')
                  .Append(Esc(i < row.Length ? row[i] : "")).Append("</td>");
            }
            sb.Append("</tr>");
        }

        if (r.Total is not null)
        {
            sb.Append("""<tr class="total">""");
            for (var i = 0; i < r.Columns.Count; i++)
            {
                var numeric = r.Columns[i].Numeric;
                sb.Append("<td").Append(numeric ? " class=\"num\"" : "").Append('>')
                  .Append(Esc(i < r.Total.Length ? r.Total[i] : "")).Append("</td>");
            }
            sb.Append("</tr>");
        }

        sb.Append("</tbody></table></div>");
    }

    private static string Sig(string action, string name, string role) =>
        $"""<div class="sig"><div class="action">{action}:</div><div class="line"></div><div class="name">{name}</div><div class="role">{role}</div></div>""";

    private static string Esc(string? s) => string.IsNullOrEmpty(s)
        ? ""
        : s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}

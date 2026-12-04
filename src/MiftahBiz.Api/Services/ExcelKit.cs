using ClosedXML.Excel;
using MiftahBiz.Api.Infra;

namespace MiftahBiz.Api.Services;

/// <summary>
/// شكل موحّد لملفات Excel التي ينزّلها العميل من مفتاح: شريط هوية سيارة آب، عنوان المستند، بطاقات الملخص، جدول مرتب
/// (ترويسة ثابتة، تصفية، تنسيق أرقام وتواريخ، صفوف متبادلة، مجموع)، اتجاه من اليمين، وإعداد طباعة أفقي بعرض الصفحة.
/// الأعلى استهلاكًا يُلوَّن بالأصفر مع شرح اللون في الملف نفسه.
/// </summary>
public static class ExcelKit
{
    public static readonly XLColor Night = XLColor.FromHtml("#24124A"), Brand = XLColor.FromHtml("#6D42EC"), BrandSoft = XLColor.FromHtml("#EFEAFE"),
        Zebra = XLColor.FromHtml("#F7F5FC"), Line = XLColor.FromHtml("#DDD6F0"), Muted = XLColor.FromHtml("#5E5679"), Ink = XLColor.FromHtml("#1E1340"),
        Hot = XLColor.FromHtml("#FFE45C"), HotSoft = XLColor.FromHtml("#FFF6BF");
    public const string Money = "#,##0.00", Int = "#,##0", When = "yyyy-mm-dd hh:mm", Day = "yyyy-mm-dd", Pct = "0.0%";
    const string Font = "Arial";

    public record Col(string Header, double Width, string? Format = null, bool Sum = false);

    public static IXLWorksheet Sheet(XLWorkbook wb, string name)
    {
        var ws = wb.Worksheets.Add(name);
        ws.RightToLeft = true;
        ws.ShowGridLines = false;
        ws.Style.Font.FontName = Font; ws.Style.Font.FontSize = 10; ws.Style.Font.FontColor = Ink;
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.FitToPages(1, 0);
        ws.PageSetup.Margins.Left = ws.PageSetup.Margins.Right = 0.4;
        return ws;
    }

    /// <summary>شريط الهوية + العنوان + سطر البيانات (الشركة، الفترة، المرجع). يُرجع أول صف فارغ بعده</summary>
    public static int Header(IXLWorksheet ws, int cols, string title, string meta)
    {
        var band = ws.Range(1, 1, 1, cols).Merge();
        band.Value = "سيارة آب  |  SyarahApp";
        band.Style.Fill.BackgroundColor = Night; band.Style.Font.FontColor = XLColor.White; band.Style.Font.Bold = true; band.Style.Font.FontSize = 16;
        band.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right; band.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center; band.Style.Alignment.Indent = 1;
        ws.Row(1).Height = 34;
        var t = ws.Range(2, 1, 2, cols).Merge();
        t.Value = title;
        t.Style.Fill.BackgroundColor = Brand; t.Style.Font.FontColor = XLColor.White; t.Style.Font.Bold = true; t.Style.Font.FontSize = 13;
        t.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right; t.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center; t.Style.Alignment.Indent = 1;
        ws.Row(2).Height = 26;
        var m = ws.Range(3, 1, 3, cols).Merge();
        m.Value = meta;
        m.Style.Fill.BackgroundColor = BrandSoft; m.Style.Font.FontColor = Muted; m.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right; m.Style.Alignment.Indent = 1;
        m.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        ws.Row(3).Height = 20;
        return 5;
    }

    /// <summary>بطاقات ملخص: عنوان صغير فوق قيمة كبيرة، بطاقتان لكل عمودين حتى يتسع الرقم</summary>
    public static int Cards(IXLWorksheet ws, int row, int cols, params (string Label, object Value, string Format)[] cards)
    {
        var per = Math.Max(1, cols / Math.Max(1, cards.Length));
        for (var i = 0; i < cards.Length; i++)
        {
            var c1 = 1 + i * per; var c2 = i == cards.Length - 1 ? cols : c1 + per - 1;
            var l = ws.Range(row, c1, row, c2).Merge(); l.Value = cards[i].Label;
            l.Style.Font.FontColor = Muted; l.Style.Font.FontSize = 9;
            var v = ws.Range(row + 1, c1, row + 1, c2).Merge(); v.Value = XLCellValue.FromObject(cards[i].Value);
            v.Style.Font.Bold = true; v.Style.Font.FontSize = 13; v.Style.NumberFormat.Format = cards[i].Format;
            foreach (var r in new[] { l, v }) { r.Style.Fill.BackgroundColor = Zebra; r.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center; }
            ws.Range(row, c1, row + 1, c2).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            ws.Range(row, c1, row + 1, c2).Style.Border.OutsideBorderColor = Line;
        }
        ws.Row(row + 1).Height = 22;
        return row + 3;
    }

    public static int Note(IXLWorksheet ws, int row, int cols, string text, XLColor? fill = null)
    {
        var r = ws.Range(row, 1, row, cols).Merge(); r.Value = text;
        r.Style.Font.FontColor = Muted; r.Style.Font.FontSize = 9; r.Style.Alignment.WrapText = true; r.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        if (fill is not null) { r.Style.Fill.BackgroundColor = fill; r.Style.Font.FontColor = Ink; }
        return row + 1;
    }

    /// <summary>جدول مرتب: ترويسة بلون الهوية، صفوف متبادلة، حدود خفيفة، تنسيقات، تصفية، صف مجموع. hot(i) = يُلوَّن بالأصفر</summary>
    public static int Table(IXLWorksheet ws, int row, Col[] cols, IReadOnlyList<object?[]> rows, Func<int, bool>? hot = null, bool freeze = true, string totalLabel = "المجموع")
    {
        var head = row;
        for (var c = 0; c < cols.Length; c++)
        {
            var h = ws.Cell(head, c + 1); h.Value = cols[c].Header;
            ws.Column(c + 1).Width = Math.Max(ws.Column(c + 1).Width, cols[c].Width);
        }
        var hr = ws.Range(head, 1, head, cols.Length);
        hr.Style.Fill.BackgroundColor = Brand; hr.Style.Font.FontColor = XLColor.White; hr.Style.Font.Bold = true;
        hr.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center; hr.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center; hr.Style.Alignment.WrapText = true;
        ws.Row(head).Height = 24;
        for (var i = 0; i < rows.Count; i++)
        {
            var r = head + 1 + i;
            for (var c = 0; c < cols.Length; c++)
            {
                var cell = ws.Cell(r, c + 1); var v = c < rows[i].Length ? rows[i][c] : null;
                cell.Value = v switch { null => Blank.Value, DateTimeOffset d => d.ToOffset(Riyadh.Offset).DateTime, DateOnly d => d.ToDateTime(TimeOnly.MinValue), _ => XLCellValue.FromObject(v) };
                if (cols[c].Format is { } f) cell.Style.NumberFormat.Format = f;
            }
            var rr = ws.Range(r, 1, r, cols.Length);
            if (hot?.Invoke(i) == true) { rr.Style.Fill.BackgroundColor = Hot; rr.Style.Font.Bold = true; }
            else if (i % 2 == 1) rr.Style.Fill.BackgroundColor = Zebra;
        }
        var last = head + rows.Count;
        var body = ws.Range(head, 1, Math.Max(head, last), cols.Length);
        body.Style.Border.InsideBorder = XLBorderStyleValues.Thin; body.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        body.Style.Border.InsideBorderColor = Line; body.Style.Border.OutsideBorderColor = Line;
        if (rows.Count > 0) ws.Range(head, 1, last, cols.Length).SetAutoFilter();
        if (freeze) { ws.SheetView.FreezeRows(head); ws.PageSetup.SetRowsToRepeatAtTop(head, head); }
        if (cols.Any(x => x.Sum) && rows.Count > 0)
        {
            var t = last + 1;
            ws.Cell(t, 1).Value = totalLabel;
            for (var c = 0; c < cols.Length; c++)
                if (cols[c].Sum)
                {
                    var L = ws.Cell(head + 1, c + 1).Address.ColumnLetter;
                    ws.Cell(t, c + 1).FormulaA1 = $"SUM({L}{head + 1}:{L}{last})";
                    ws.Cell(t, c + 1).Style.NumberFormat.Format = cols[c].Format ?? Money;
                }
            var tr = ws.Range(t, 1, t, cols.Length);
            tr.Style.Font.Bold = true; tr.Style.Fill.BackgroundColor = BrandSoft;
            tr.Style.Border.TopBorder = XLBorderStyleValues.Medium; tr.Style.Border.TopBorderColor = Brand;
            last = t;
        }
        return last + 2;
    }

    /// <summary>عدد المركبات التي تُلوَّن بالأصفر: أعلى 5، أو أقل إن كانت المركبات قليلة</summary>
    public static int HotCount(int vehicles) => vehicles <= 1 ? vehicles : Math.Min(5, Math.Max(1, (int)Math.Ceiling(vehicles * 0.25)));

    public static byte[] Save(XLWorkbook wb)
    {
        wb.Style.Font.FontName = Font;
        using var ms = new MemoryStream(); wb.SaveAs(ms); return ms.ToArray();
    }
}

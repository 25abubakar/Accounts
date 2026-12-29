using System.Globalization;
using System.Text.RegularExpressions;
using Accounts.DTOs;
using Accounts.Services.Ocr.Interfaces;

namespace Accounts.Services.Ocr.Parsers;

public sealed class ZelisFormat1EobParser : IZelisFormat1EobParser
{
    private static readonly Regex DateRangeRx = new(
        @"^\d{1,2}/\d{1,2}(?:/\d{2,4})?-\d{1,2}/\d{1,2}(?:/\d{2,4})?$",
        RegexOptions.Compiled);
    private static readonly Regex CptRx = new(@"^(?=.*\d)[A-Z0-9]{5}$", RegexOptions.Compiled);
    private static readonly HashSet<string> CheckReject = new(StringComparer.OrdinalIgnoreCase)
    {
        "Payment", "Date", "Check", "No", "Number", "ID", "Amount", "To"
    };

    private readonly IPdfTextExtractor _extractor;
    public ZelisFormat1EobParser(IPdfTextExtractor extractor) => _extractor = extractor;

    public ParsedEobHeader Parse(byte[] pdfBytes)
    {
        var pages = _extractor.ExtractPages(pdfBytes);
        var result = new ParsedEobHeader { Source = "Zelis Docs", DocTitle = "ZELIS EXPLANATION OF PAYMENT" };
        if (pages.Count == 0) return result;
        if (pages.All(page => page.WordCount == 0))
            result.Warnings.Add("This PDF has no extractable text. Scanned image remittances cannot be read from text.");
        ParseHeader(pages, result);

        ParsedPatient? patient = null;
        ParsedProcedure? lastProcedure = null;
        foreach (var page in pages)
        {
            for (var i = 0; i < page.Lines.Count; i++)
            {
                var line = page.Lines[i];
                var text = LineText(line);
                if (TryReadClaimIdentity(text, page.Lines, i, out var started))
                {
                    if (patient != null && CanAttachIdentity(patient, started))
                    {
                        MergeIdentity(patient, started);
                        FillNearbyName(patient, page.Lines, i);
                        continue;
                    }

                    patient = started;
                    lastProcedure = null;
                    FillNearbyName(patient, page.Lines, i);
                    result.Patients.Add(patient);
                    continue;
                }

                if (patient == null) continue;
                ApplyPatientIdentity(text, patient);
                FillNameFromLine(patient, text);
                if (text.StartsWith("Totals", StringComparison.OrdinalIgnoreCase)
                    || text.StartsWith("Claim Total", StringComparison.OrdinalIgnoreCase)
                    || text.StartsWith("Column Totals", StringComparison.OrdinalIgnoreCase))
                {
                    ParsePatientTotals(line, patient);
                    continue;
                }

                if (TryParseProcedure(line, lastProcedure, out var procedure))
                {
                    patient.Procedures.Add(procedure);
                    lastProcedure = procedure;
                }
            }
        }

        result.Patients = result.Patients
            .Where(item => !string.IsNullOrWhiteSpace(item.PatientNo)
                || !string.IsNullOrWhiteSpace(item.PatientName)
                || item.Procedures.Count > 0)
            .ToList();
        result.DocumentTotals = BuildDocumentTotals(result, pages);
        if (string.IsNullOrWhiteSpace(result.CheckEFT))
            result.CheckEFT = FallbackCheckIdentity(pages, result);
        if (result.Patients.Count == 0) result.Warnings.Add("Zelis claims were not found.");
        if (result.Patients.Any(x => x.Procedures.Count == 0)) result.Warnings.Add("One or more Zelis claims contain no service lines.");
        return result;
    }

    private static void ParseHeader(IReadOnlyList<PdfPageLines> pages, ParsedEobHeader result)
    {
        var lines = pages.SelectMany(page => page.Lines).Select(LineText).ToList();
        var text = string.Join("\n", lines);
        result.CheckEFT = FirstCheck(text,
            @"Payment[ \t]*ID:[ \t]*([A-Za-z0-9-]+)",
            @"Payer[ \t]*Ck[ \t]*#:[ \t]*([A-Za-z0-9-]+)",
            @"Check[ \t]*#:[ \t]*([A-Za-z0-9-]+)",
            @"Check[ \t]*Number:[ \t]*([A-Za-z0-9-]+)",
            @"Check[ \t]*No\.?[ \t]*:?[ \t]*([A-Za-z0-9-]+)",
            @"\bPID:[ \t]*([A-Za-z0-9-]+)",
            @"ePayment[ \t]+Transmittal[ \t]+([A-Za-z0-9-]+)");
        result.StatementDate = FirstMatch(text,
            @"Date:[ \t]*(\d{1,2}/\d{1,2}/\d{2,4})",
            @"Payment[ \t]*Date:[ \t]*(\d{1,2}/\d{1,2}/\d{2,4})",
            @"Paid[ \t]*Date:[ \t]*(\d{1,2}/\d{1,2}/\d{2,4})",
            @"Payment[ \t]*Date:[ \t]*([A-Za-z]+[ \t]+\d{1,2},[ \t]*\d{4})");
        result.StatementDateParsed = ServiceDateParser.Parse(result.StatementDate)
            ?? (DateTime.TryParse(result.StatementDate, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var parsedDate)
                ? parsedDate
                : null);
        result.ProviderId = FirstMatch(text, @"Payee[ \t]*ID:[ \t]*([^\s]+)", @"Provider's[ \t]*TIN:[ \t]*([^\s]+)");
        result.ProviderName = Match(text, @"Payee:[ \t]*(.+?)(?:\r?\n|Payer:)");
        result.InsuranceName = Match(text, @"Payer:[ \t]*(.+?)(?:\r?\n|Payer[ \t]*Ck)")
            ?? Match(text, @"Claim[ \t]*Payor:[ \t]*(.+)");
        result.TaxId = result.ProviderId;
    }

    private static bool TryReadClaimIdentity(string text, IReadOnlyList<TextLine> lines, int index, out ParsedPatient patient)
    {
        patient = null!;
        var acct = ReadAccount(text);
        var name = ReadName(text);
        var starts = text.StartsWith("Patient:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("PT:", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Patient Acct", StringComparison.OrdinalIgnoreCase)
            || text.Contains("PT. ACCT", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Patient#:", StringComparison.OrdinalIgnoreCase);
        if (!starts) return false;

        patient = new ParsedPatient
        {
            PatientName = name,
            PatientNo = acct,
            ICN = FirstMatch(text, @"Claim[ \t]*Number:[ \t]*([^\s]+)", @"Claim[ \t]*#:[ \t]*([^\s]+)", @"CLAIM[ \t]*#:[ \t]*([^\s]+)"),
            MID = FirstMatch(text, @"Insured[ \t]*ID:[ \t]*([^\s]+)", @"PLAN[ \t]*ID:[ \t]*([^\s]+)", @"Policy[ \t]*#:[ \t]*([^\s]+)")
        };
        FillNearbyName(patient, lines, index);
        return true;
    }

    private static bool CanAttachIdentity(ParsedPatient current, ParsedPatient started)
    {
        if (current.Procedures.Count > 0)
            return false;
        if (string.IsNullOrWhiteSpace(current.PatientNo) && !string.IsNullOrWhiteSpace(started.PatientNo))
            return true;
        if (!string.IsNullOrWhiteSpace(current.PatientNo) && string.IsNullOrWhiteSpace(started.PatientNo))
            return true;
        return !string.IsNullOrWhiteSpace(current.PatientNo)
            && string.Equals(current.PatientNo, started.PatientNo, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(started.ICN) || string.Equals(current.ICN, started.ICN, StringComparison.OrdinalIgnoreCase));
    }

    private static void MergeIdentity(ParsedPatient current, ParsedPatient started)
    {
        current.PatientNo ??= started.PatientNo;
        current.ICN ??= started.ICN;
        current.MID ??= started.MID;
        if (IsWeakName(current.PatientName) && !IsWeakName(started.PatientName))
            current.PatientName = started.PatientName;
    }

    private static void ApplyPatientIdentity(string text, ParsedPatient patient)
    {
        patient.PatientNo ??= ReadAccount(text);
        patient.ICN ??= FirstMatch(text, @"Claim[ \t]*Number:[ \t]*([^\s]+)", @"Claim[ \t]*#:[ \t]*([^\s]+)", @"CLAIM[ \t]*#:[ \t]*([^\s]+)");
        patient.MID ??= FirstMatch(text, @"Insured[ \t]*ID:[ \t]*([^\s]+)", @"PLAN[ \t]*ID:[ \t]*([^\s]+)", @"Policy[ \t]*#:[ \t]*([^\s]+)");
        if (IsWeakName(patient.PatientName))
            patient.PatientName = ReadName(text);
    }

    private static void FillNearbyName(ParsedPatient patient, IReadOnlyList<TextLine> lines, int index)
    {
        if (!IsWeakName(patient.PatientName)) return;

        if (index > 0 && index + 1 < lines.Count)
        {
            var previous = FirstNameToken(LineText(lines[index - 1]));
            var next = FirstNameToken(LineText(lines[index + 1]));
            if (previous != null && next != null)
            {
                patient.PatientName = $"{previous} {next}";
                return;
            }
        }

        for (var offset = 1; offset <= 2 && index + offset < lines.Count; offset++)
        {
            var candidate = LineText(lines[index + offset]);
            if (LooksLikePersonName(candidate))
            {
                patient.PatientName = candidate;
                return;
            }
        }
    }

    private static void FillNameFromLine(ParsedPatient patient, string text)
    {
        if (!IsWeakName(patient.PatientName)) return;
        if (LooksLikePersonName(text))
            patient.PatientName = text;
    }

    private static string? ReadAccount(string text)
    {
        var acct = FirstMatch(text,
            @"Patient[ \t]*Acct[ \t]*#:[ \t]*([A-Za-z0-9-]+)",
            @"PT\.[ \t]*ACCT:[ \t]*([A-Za-z0-9-]+)",
            @"Patient#:[ \t]*([A-Za-z0-9-]+)");
        if (string.IsNullOrWhiteSpace(acct)) return null;
        if (acct.Equals("GRP", StringComparison.OrdinalIgnoreCase) || acct.Equals("GRP:", StringComparison.OrdinalIgnoreCase))
            return null;
        return acct;
    }

    private static string? ReadName(string text)
    {
        var name = Match(text, @"Patient:[ \t]*(.+?)(?:[ \t]+Patient[ \t]*Acct|[ \t]+Provider:|$)")
            ?? Match(text, @"PT:[ \t]*(.+?)(?:[ \t]+PT\.|$)");
        return IsWeakName(name) ? null : name;
    }

    private static bool TryParseProcedure(TextLine line, ParsedProcedure? previous, out ParsedProcedure procedure)
    {
        procedure = null!;
        var words = line.Words;
        if (words.Count < 3) return false;

        var hasDate = DateRangeRx.IsMatch(words[0].Text);
        WordBox? proc;
        string dateRange;
        if (hasDate)
        {
            if (words.Count < 4) return false;
            proc = words.FirstOrDefault(w => w.Left >= 80 && w.Left < 170 && CptRx.IsMatch(w.Text));
            dateRange = words[0].Text;
        }
        else if (previous != null && CptRx.IsMatch(words[0].Text) && words.Any(word => word.Text.Contains('$') && Money(word.Text).HasValue))
        {
            proc = words[0];
            dateRange = previous.DateOfService ?? "";
        }
        else return false;

        if (proc == null) return false;
        var modifier = words.FirstOrDefault(w => w.Left > proc.Right && w.Left < 170 && Regex.IsMatch(w.Text, @"^[A-Z0-9]{2}$"));
        var monies = words.Where(w => Money(w.Text).HasValue).Select(w => Money(w.Text)!.Value).ToList();
        procedure = new ParsedProcedure
        {
            DateOfService = dateRange,
            DateOfServiceParsed = ParseServiceDate(dateRange) ?? previous?.DateOfServiceParsed,
            ProcedureCode = proc.Text,
            Modifiers = modifier?.Text,
            NOS = words.FirstOrDefault(w => w.Left >= 155 && w.Left < 200 && Decimal(w.Text).HasValue)?.Text,
            Billed = MoneyAt(words, 200, 265) ?? monies.ElementAtOrDefault(0),
            ProviderDiscount = MoneyAt(words, 265, 320),
            OtherAdjustments = MoneyAt(words, 320, 370),
            Allowed = MoneyAt(words, 370, 435) ?? (monies.Count > 1 ? monies[1] : null),
            PatientResponsibility = MoneyAt(words, 435, 485) ?? (monies.Count > 0 ? monies[^1] : null),
            ProviderPaid = MoneyAt(words, 485, 560) ?? (monies.Count > 1 ? monies[^2] : monies.LastOrDefault())
        };
        var reasonText = string.Join(" ", words.Where(w => w.Left >= 530).Select(w => w.Text));
        AddReasonCodes(procedure, reasonText);
        return true;
    }

    private static DateTime? ParseServiceDate(string? dateRange)
    {
        if (string.IsNullOrWhiteSpace(dateRange)) return null;
        var parts = dateRange.Split('-', 2, StringSplitOptions.TrimEntries);
        var start = parts[0];
        var end = parts.Length > 1 ? parts[1] : start;
        if (start.Count(ch => ch == '/') == 1)
        {
            var year = end.Split('/').LastOrDefault();
            if (year is { Length: 2 or 4 })
                start = $"{start}/{year}";
        }
        return ServiceDateParser.Parse(start);
    }

    private static void AddReasonCodes(ParsedProcedure procedure, string text)
    {
        foreach (Match match in Regex.Matches(text, @"\b(CO|OA|PR|PI)-?([A-Z0-9]+)\b", RegexOptions.IgnoreCase))
        {
            var code = $"{match.Groups[1].Value.ToUpperInvariant()}-{match.Groups[2].Value.ToUpperInvariant()}";
            if (procedure.GrpRows.Any(x => x.GRPCode == code)) continue;
            var amount = code.StartsWith("PR-", StringComparison.Ordinal) ? procedure.PatientResponsibility : procedure.ProviderDiscount;
            procedure.GrpRows.Add(new ParsedGrp { GRPCode = code, RcAmt = amount, Remark = text });
            if (code == "PR-2")
            {
                procedure.CoInsurance = procedure.PatientResponsibility;
            }
            else if (code == "PR-3") procedure.Copay = procedure.PatientResponsibility;
            else if (code == "PR-1") procedure.Deductible = procedure.PatientResponsibility;
        }
    }

    private static void ParsePatientTotals(TextLine line, ParsedPatient patient)
    {
        patient.Billed = MoneyAt(line.Words, 200, 265) ?? patient.Billed;
        patient.ProviderDiscount = MoneyAt(line.Words, 265, 320) ?? patient.ProviderDiscount;
        patient.OtherAdjustments = MoneyAt(line.Words, 320, 370) ?? patient.OtherAdjustments;
        patient.Allowed = MoneyAt(line.Words, 370, 435) ?? patient.Allowed;
        patient.PatientResponsibility = MoneyAt(line.Words, 435, 485) ?? patient.PatientResponsibility;
        patient.ProviderPaid = MoneyAt(line.Words, 485, 560) ?? patient.ProviderPaid;
        patient.Net = patient.ProviderPaid;
    }

    private static ParsedDocumentTotals BuildDocumentTotals(ParsedEobHeader result, IReadOnlyList<PdfPageLines> pages)
    {
        var lines = pages.SelectMany(page => page.Lines).ToList();
        var totalLine = lines.FirstOrDefault(x =>
        {
            var text = LineText(x);
            return text.StartsWith("Total Payment", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("Check Totals", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Total Paid By Payor", StringComparison.OrdinalIgnoreCase);
        });
        var check = totalLine == null ? null : Money(totalLine.Words.LastOrDefault(w => Money(w.Text).HasValue)?.Text);
        if (check == null)
        {
            var paid = lines.FirstOrDefault(x => LineText(x).StartsWith("Total:", StringComparison.OrdinalIgnoreCase));
            check = paid == null ? null : Money(paid.Words.LastOrDefault(w => Money(w.Text).HasValue)?.Text);
        }
        return new ParsedDocumentTotals
        {
            ClaimCount = result.Patients.Count,
            Billed = result.Patients.Sum(x => x.Billed ?? 0m),
            Allowed = result.Patients.Sum(x => x.Allowed ?? 0m),
            ProviderDiscount = result.Patients.Sum(x => x.ProviderDiscount ?? 0m),
            Adjustment = result.Patients.Sum(x => x.OtherAdjustments ?? 0m),
            RC = result.Patients.Sum(x => x.PatientResponsibility ?? 0m),
            ProviderPaid = check ?? result.Patients.Sum(x => x.ProviderPaid ?? 0m),
            CheckAmount = check
        };
    }

    private static string? FallbackCheckIdentity(IReadOnlyList<PdfPageLines> pages, ParsedEobHeader result)
    {
        var first = pages.SelectMany(page => page.Lines).Select(LineText).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
        var token = first?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(token) && Regex.IsMatch(token, @"^\d{8}[A-Z]\d{2}$"))
            return token;
        return result.Patients.Select(patient => patient.ICN).FirstOrDefault(icn => !string.IsNullOrWhiteSpace(icn));
    }

    private static bool IsWeakName(string? name) =>
        string.IsNullOrWhiteSpace(name)
        || name.StartsWith("Provider", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Insured", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Medicare", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Patient", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Action Associates", StringComparison.OrdinalIgnoreCase)
        || name.Contains("ACCT", StringComparison.OrdinalIgnoreCase)
        || name.Contains("PT.", StringComparison.OrdinalIgnoreCase)
        || name.Contains("GRP", StringComparison.OrdinalIgnoreCase)
        || name.Contains("DOB", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikePersonName(string text) =>
        Regex.IsMatch(text, @"^[A-Z][A-Z .'-]+(?:[ \t]+[A-Z][A-Z .'-]+)+$")
        && !text.Contains("Provider", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("Dates", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("Claim", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("Payment", StringComparison.OrdinalIgnoreCase);

    private static string? FirstNameToken(string text)
    {
        var token = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token != null && Regex.IsMatch(token, @"^[A-Z][A-Z'-]+$") ? token : null;
    }

    private static decimal? MoneyAt(IReadOnlyList<WordBox> words, double min, double max) => Money(words.FirstOrDefault(w => w.Left >= min && w.Left < max && Money(w.Text).HasValue)?.Text);
    private static decimal? Money(string? value) { var text = value?.Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal); return decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null; }
    private static decimal? Decimal(string? value) => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) ? number : null;
    private static string? Match(string text, string pattern) { var m = Regex.Match(text, pattern, RegexOptions.IgnoreCase); return m.Success ? m.Groups[1].Value.Trim() : null; }
    private static string Clean(string text) => Regex.Replace(text.Trim(), @"\s+", " ");
    private static string LineText(TextLine line) =>
        Clean(line.Words.Count > 0 ? string.Join(" ", line.Words.Select(word => word.Text)) : line.Text);
    private static string? FirstMatch(string text, params string[] patterns)
    {
        foreach (var pattern in patterns)
        {
            var value = Match(text, pattern);
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return null;
    }

    private static string? FirstCheck(string text, params string[] patterns)
    {
        foreach (var pattern in patterns)
        {
            var value = Match(text, pattern);
            if (!string.IsNullOrWhiteSpace(value) && !CheckReject.Contains(value))
                return value;
        }
        return null;
    }
}

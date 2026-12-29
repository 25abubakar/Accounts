using System.Globalization;
using System.Text.RegularExpressions;
using Accounts.DTOs;
using Accounts.Services.Ocr.Interfaces;

namespace Accounts.Services.Ocr.Parsers;

/// <summary>
/// Parses the fixed-column Availity Remittance Notice. Availity prints several
/// logical fields on one text line, so the parser uses PDF X positions instead
/// of treating every numeric token as the next amount.
/// </summary>
public sealed class AvailityEobParser : IAvailityEobParser
{
    private readonly IPdfTextExtractor _extractor;

    public AvailityEobParser(IPdfTextExtractor extractor) => _extractor = extractor;

    public ParsedEobHeader Parse(byte[] pdfBytes)
    {
        var pages = _extractor.ExtractPages(pdfBytes, yTolerance: 3.5, xGap: 0.75);
        var header = new ParsedEobHeader { Source = "AVAILITY Docs" };
        if (pages.Count == 0) return header;
        if (pages.All(page => page.WordCount == 0))
            header.Warnings.Add("This PDF has no extractable text. Scanned image remittances cannot be read from text.");

        ParseHeader(pages[0], header);
        ParsedPatient? patient = null;
        ParsedProcedure? procedure = null;

        foreach (var page in pages)
        {
            for (var index = 0; index < page.Lines.Count; index++)
            {
                var line = page.Lines[index];
                var text = LineText(line);

                if (IsPatientHeader(text))
                {
                    patient = ParsePatient(line);
                    procedure = null;
                    if (patient != null) header.Patients.Add(patient);
                    continue;
                }

                if (patient != null && text.StartsWith("PT RESP ", StringComparison.OrdinalIgnoreCase))
                {
                    ParsePatientTotals(line, patient);
                    continue;
                }

                if (patient != null && text.StartsWith("ADJ TO TOTALS", StringComparison.OrdinalIgnoreCase))
                {
                    ParsePatientAdjustments(line, patient);
                    continue;
                }

                if (patient != null && TryParseProcedure(line, out var parsedProcedure))
                {
                    procedure = parsedProcedure;
                    patient.Procedures.Add(procedure);
                    continue;
                }

                if (procedure != null && TryParseStandaloneGroup(line, out var group))
                {
                    procedure.GrpRows.Add(group);
                    ApplyGroupAmount(procedure, group);
                    continue;
                }

                if (text.StartsWith("TOTALS:", StringComparison.OrdinalIgnoreCase))
                {
                    var valuesLine = page.Lines.Skip(index + 1)
                        .FirstOrDefault(candidate => candidate.Words.Count >= 9 && candidate.Words.Any(w => IsMoney(w.Text)));
                    if (valuesLine != null) header.DocumentTotals = ParseDocumentTotals(valuesLine);
                }
            }
        }

        if (header.DocumentTotals != null)
            header.DocumentTotals.ProviderDiscount = header.Patients
                .SelectMany(p => p.Procedures)
                .Sum(p => p.ProviderDiscount ?? 0m);

        PreferCompactLayoutWhenRicher(pages, header);

        if (header.DocumentTotals == null)
            header.DocumentTotals = BuildTotalsFromPatients(header);
        if (header.DocumentTotals == null) header.Warnings.Add("Availity document totals could not be read.");
        if (header.Patients.Count == 0) header.Warnings.Add("Availity patient claims could not be read.");
        return header;
    }

    /// <summary>
    /// Availity remittance variants (UMR/LMA/UHC) often pack POS/NOS/CPT and amounts on one line.
    /// Legacy LT OCR used token parsing; the X-position path above misses those layouts.
    /// </summary>
    private static void ParseCompactTextLayout(IReadOnlyList<PdfPageLines> pages, ParsedEobHeader header)
    {
        var lines = pages
            .SelectMany(page => page.Lines)
            .Select(LineText)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .TakeWhile(line => !line.StartsWith("GLOSSARY", StringComparison.OrdinalIgnoreCase))
            .ToList();

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (!line.StartsWith("NAME", StringComparison.OrdinalIgnoreCase)) continue;

            var patient = ParseCompactPatientHeader(line);
            if (patient == null) continue;

            patient.Procedures.AddRange(ExtractCompactProcedures(lines, index));
            ApplyCompactPatientTotals(lines, index, patient);
            ApplyCompactPatientAdjustments(lines, index, patient);
            header.Patients.Add(patient);
        }

        if (header.DocumentTotals == null)
            header.DocumentTotals = ParseCompactDocumentTotals(lines);
    }

    private static ParsedPatient? ParseCompactPatientHeader(string line)
    {
        var match = Regex.Match(line,
            @"NAME\s+(.*?)\s+MID\s*(.*?)\s+ACNT\s+(\S+)\s+ICN\s+(\S+)",
            RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        return new ParsedPatient
        {
            PatientName = match.Groups[1].Value.Trim(),
            MID = NullIfEmpty(match.Groups[2].Value.Trim()),
            PatientNo = match.Groups[3].Value.Trim(),
            ICN = match.Groups[4].Value.Trim()
        };
    }

    private static List<ParsedProcedure> ExtractCompactProcedures(IReadOnlyList<string> lines, int patientIndex)
    {
        var procedures = new List<ParsedProcedure>();
        for (var i = patientIndex + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (IsPatientOrTotalsBoundary(line)) break;
            if (line.StartsWith("REM:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("SUB NOS:", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(line, @"^[A-Z]{2}-[A-Z0-9]+$", RegexOptions.IgnoreCase))
                continue;

            if (!TryParseCompactProcedureLine(line, out var procedure)) continue;
            CollectCompactProcedureContinuations(lines, i, procedure);
            procedures.Add(procedure);
        }

        return procedures;
    }

    private static bool TryParseCompactProcedureLine(string line, out ParsedProcedure procedure)
    {
        procedure = null!;
        var tokens = Regex.Split(line.Trim(), @"\s+")
            .Where(token => !string.IsNullOrWhiteSpace(token))
            .ToList();
        if (tokens.Count < 8) return false;

        var index = 0;
        string? rend = null;
        if (Regex.IsMatch(tokens[index], @"^\d{8,12}$"))
        {
            rend = tokens[index++];
            if (index >= tokens.Count) return false;
        }

        var dayMonth = tokens[index++];
        var dateOfService = index < tokens.Count ? tokens[index++] : null;
        if (index >= tokens.Count) return false;

        var validPos = new HashSet<string>(StringComparer.Ordinal)
        {
            "01", "02", "03", "11", "12", "20", "21", "22", "23", "31", "32", "33", "41", "49", "50", "51", "52",
            "53", "54", "55", "56", "57", "60", "61", "62", "65", "71", "72", "81", "99"
        };

        string? pos;
        string? nos;
        if (index + 1 < tokens.Count
            && validPos.Contains(tokens[index])
            && Regex.IsMatch(tokens[index + 1], @"^\d{1,2}$"))
        {
            pos = tokens[index++];
            nos = tokens[index++];
        }
        else
        {
            pos = null;
            nos = tokens[index++];
        }

        if (index >= tokens.Count) return false;
        var procedureCode = tokens[index++];

        var modifiers = new List<string>();
        while (index < tokens.Count && !IsMoneyToken(tokens[index]))
        {
            if (Regex.IsMatch(tokens[index], @"^[A-Za-z0-9]{1,4}$"))
                modifiers.Add(tokens[index]);
            index++;
        }

        if (index + 3 >= tokens.Count) return false;
        TryMoney(tokens[index++], out var billed);
        TryMoney(tokens[index++], out var allowed);
        TryMoney(tokens[index++], out var deduct);
        TryMoney(tokens[index++], out var coins);

        procedure = new ParsedProcedure
        {
            RenderingProviderId = rend,
            DayMonth = dayMonth,
            DateOfService = dateOfService,
            DateOfServiceParsed = ServiceDateParser.Parse(dateOfService),
            POS = pos,
            NOS = nos,
            ProcedureCode = procedureCode,
            Modifiers = NullIfEmpty(string.Join(" ", modifiers)),
            Billed = billed,
            Allowed = allowed,
            Deductible = deduct,
            CoInsurance = coins
        };

        var remaining = tokens.Skip(index).ToList();
        if (remaining.Count >= 3
            && Regex.IsMatch(remaining[0], @"^[A-Z]{2}-[A-Z0-9]+$", RegexOptions.IgnoreCase))
        {
            if (TryMoney(remaining[1], out var rcAmt))
            {
                var group = new ParsedGrp { GRPCode = remaining[0], RcAmt = rcAmt, Remark = remaining[0] };
                procedure.GrpRows.Add(group);
                ApplyGroupAmount(procedure, group);
            }

            if (remaining.Count >= 3 && TryMoney(remaining[2], out var paidFromGroup))
                procedure.ProviderPaid = paidFromGroup;
        }
        else if (remaining.Count > 0 && TryMoney(remaining[0], out var paid))
        {
            procedure.ProviderPaid = paid;
        }

        foreach (Match groupMatch in Regex.Matches(line, @"([A-Z]{2}-[A-Z0-9]+)\s+(-?[\d.]+)"))
        {
            if (!TryMoney(groupMatch.Groups[2].Value, out var amount)) continue;
            if (procedure.GrpRows.Any(row => string.Equals(row.GRPCode, groupMatch.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
                continue;
            var group = new ParsedGrp
            {
                GRPCode = groupMatch.Groups[1].Value,
                RcAmt = amount,
                Remark = groupMatch.Groups[1].Value
            };
            procedure.GrpRows.Add(group);
            ApplyGroupAmount(procedure, group);
        }

        return true;
    }

    private static void CollectCompactProcedureContinuations(
        IReadOnlyList<string> lines,
        int procedureLineIndex,
        ParsedProcedure procedure)
    {
        for (var j = procedureLineIndex + 1; j < lines.Count; j++)
        {
            var nextLine = lines[j];
            if (IsPatientOrTotalsBoundary(nextLine)) break;
            if (Regex.IsMatch(nextLine, @"^\d{8,12}\s")) break;

            foreach (Match match in Regex.Matches(nextLine, @"([A-Z]{2}-[A-Z0-9]+)\s+(-?[\d.]+)"))
            {
                if (!TryMoney(match.Groups[2].Value, out var amount)) continue;
                var group = new ParsedGrp
                {
                    GRPCode = match.Groups[1].Value,
                    RcAmt = amount,
                    Remark = match.Groups[1].Value
                };
                procedure.GrpRows.Add(group);
                ApplyGroupAmount(procedure, group);
            }

            if (!nextLine.StartsWith("REM:", StringComparison.OrdinalIgnoreCase)) continue;
            var remCodes = Regex.Matches(nextLine, @"[A-Z]{1,2}\d+", RegexOptions.IgnoreCase)
                .Select(match => match.Value)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var code in remCodes) procedure.Remarks.Add(code);
        }
    }

    private static void ApplyCompactPatientTotals(IReadOnlyList<string> lines, int patientIndex, ParsedPatient patient)
    {
        for (var j = patientIndex + 1; j < lines.Count; j++)
        {
            var line = lines[j];
            if (line.StartsWith("NAME", StringComparison.OrdinalIgnoreCase)) break;

            var combined = Regex.Match(line,
                @"PT RESP\s+(-?[\d.]+)\s+CLAIM TOTALS\s+(-?[\d.]+)\s+(-?[\d.]+)\s+(-?[\d.]+)\s+(-?[\d.]+)\s+(-?[\d.]+)\s+(-?[\d.]+)\b",
                RegexOptions.IgnoreCase);
            if (!combined.Success) continue;

            if (TryMoney(combined.Groups[1].Value, out var ptResp)) patient.PatientResponsibility = ptResp;
            if (TryMoney(combined.Groups[2].Value, out var billed)) patient.Billed = billed;
            if (TryMoney(combined.Groups[3].Value, out var allowed)) patient.Allowed = allowed;
            if (TryMoney(combined.Groups[4].Value, out var deduct)) patient.Deductible = deduct;
            if (TryMoney(combined.Groups[5].Value, out var coins)) patient.CoInsurance = coins;
            if (TryMoney(combined.Groups[6].Value, out var rc)) patient.RcAmount = rc;
            if (TryMoney(combined.Groups[7].Value, out var paid)) patient.ProviderPaid = paid;
            patient.ProviderDiscount = patient.Procedures.Sum(proc => proc.ProviderDiscount ?? 0m);
            patient.OtherAdjustments = patient.Procedures.Sum(proc => proc.OtherAdjustments ?? 0m);
            return;
        }
    }

    private static void ApplyCompactPatientAdjustments(IReadOnlyList<string> lines, int patientIndex, ParsedPatient patient)
    {
        for (var j = patientIndex + 1; j < lines.Count; j++)
        {
            var line = lines[j];
            if (line.StartsWith("NAME", StringComparison.OrdinalIgnoreCase)) break;
            if (!line.StartsWith("ADJ TO TOTALS", StringComparison.OrdinalIgnoreCase)) continue;

            var interest = Regex.Match(line, @"INTEREST\s+(-?[\d.]+)", RegexOptions.IgnoreCase);
            if (interest.Success && TryMoney(interest.Groups[1].Value, out var interestAmt)) patient.Interest = interestAmt;
            var late = Regex.Match(line, @"LATE FILING CHARGE\s+(-?[\d.]+)", RegexOptions.IgnoreCase);
            if (late.Success && TryMoney(late.Groups[1].Value, out var lateAmt)) patient.LateFiling = lateAmt;
            var net = Regex.Match(line, @"NET\s+(-?[\d.]+)", RegexOptions.IgnoreCase);
            if (net.Success && TryMoney(net.Groups[1].Value, out var netAmt)) patient.Net = netAmt;
            return;
        }
    }

    private static ParsedDocumentTotals? ParseCompactDocumentTotals(IReadOnlyList<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (!lines[i].StartsWith("TOTALS:", StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 2 >= lines.Count) return null;

            var tokens = Regex.Split(lines[i + 2].Trim(), @"\s+")
                .Where(token => !string.IsNullOrWhiteSpace(token))
                .ToArray();
            if (tokens.Length < 9 || !int.TryParse(tokens[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var claims))
                return null;

            TryMoney(tokens[1], out var billed);
            TryMoney(tokens[2], out var allowed);
            TryMoney(tokens[3], out var deduct);
            TryMoney(tokens[4], out var coins);
            TryMoney(tokens[5], out var rc);
            TryMoney(tokens[6], out var paid);
            TryMoney(tokens[7], out var adj);
            TryMoney(tokens[8], out var check);

            return new ParsedDocumentTotals
            {
                ClaimCount = claims,
                Billed = billed,
                Allowed = allowed,
                Deductible = deduct,
                CoInsurance = coins,
                RC = rc,
                ProviderPaid = paid,
                Adjustment = adj,
                CheckAmount = check
            };
        }

        return null;
    }

    private static bool IsPatientOrTotalsBoundary(string line) =>
        line.StartsWith("NAME", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("TOTALS", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("ADJ TO TOTALS", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("PT RESP", StringComparison.OrdinalIgnoreCase);

    private static bool IsMoneyToken(string token) => TryMoney(token, out _);

    private static void ParseHeader(PdfPageLines page, ParsedEobHeader header)
    {
        var lines = page.Lines;
        var fullText = page.FullText;
        header.DocTitle = fullText.Contains("AVAILITY", StringComparison.OrdinalIgnoreCase)
            ? "AVAILITY REMITTANCE NOTICE"
            : "REMITTANCE NOTICE";

        var addressLines = lines.Where(l => l.Bottom > page.Height * .86 && l.Left < page.Width * .45)
            .Select(l => JoinWords(l, 0, page.Width * .45))
            .Where(s => !string.IsNullOrWhiteSpace(s) && !Regex.IsMatch(s, @"^[pf]:", RegexOptions.IgnoreCase))
            .ToList();
        header.Address = NullIfEmpty(string.Join(", ", addressLines));
        header.Phone = MatchValue(fullText, @"\bp:\s*([\d() .-]{10,})");
        header.Fax = MatchValue(fullText, @"\bf:\s*([\d() .-]{10,})");
        header.CheckEFT = MatchValue(fullText, @"CHECK/EFT\s*#?:?\s*([A-Za-z0-9_-]+)");
        header.ProviderId = MatchValue(fullText, @"PROVIDER\s*#?:?\s*([A-Za-z0-9_-]+)");
        header.NPI = MatchValue(fullText, @"NPI\s*#?:?\s*(\d{10})");

        var checkLine = lines.FirstOrDefault(l => l.Text.Contains("CHECK/EFT", StringComparison.OrdinalIgnoreCase));
        var statementDate = checkLine?.Words.Select(w => w.Text)
            .FirstOrDefault(value => Regex.IsMatch(value, @"^\d{1,2}/\d{1,2}/\d{2,4}$"));
        header.StatementDate = statementDate;
        header.StatementDateParsed = ServiceDateParser.Parse(statementDate);

        var partyEnd = FindIndex(lines, l => l.Text.TrimStart().StartsWith("PROVIDER", StringComparison.OrdinalIgnoreCase));
        if (partyEnd >= 3)
        {
            var partyLines = lines.Skip(partyEnd - 3).Take(3).ToList();
            var splitX = page.Width / 2d;
            var insurer = partyLines.Select(l => JoinWords(l, 0, splitX)).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            var provider = partyLines.Select(l => JoinWords(l, splitX, page.Width)).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            header.InsuranceName = insurer.FirstOrDefault();
            header.InsuranceAddress = NullIfEmpty(string.Join(", ", insurer.Skip(1)));
            header.ProviderName = provider.FirstOrDefault();
            header.ProviderAddress = NullIfEmpty(string.Join(", ", provider.Skip(1)));
        }
    }

    private static bool IsPatientHeader(string text) =>
        Regex.IsMatch(text, @"^NAME\s+.*\bMID\b.*\bACNT\b.*\bICN\b", RegexOptions.IgnoreCase);

    private static ParsedPatient? ParsePatient(TextLine line) =>
        ParseCompactPatientHeader(LineText(line));

    private static bool TryParseProcedure(TextLine line, out ParsedProcedure procedure)
    {
        procedure = null!;
        var words = line.Words;
        if (words.Count < 8) return false;
        var procWord = words.FirstOrDefault(w => w.Left >= 175 && w.Left < 250 && Regex.IsMatch(w.Text, @"^[A-Z0-9]{5}$"));
        var posWord = words.FirstOrDefault(w => w.Left >= 130 && w.Left < 160 && Regex.IsMatch(w.Text, @"^\d{2}$"));
        if (procWord == null || MoneyAt(words, 250, 300) == null) return false;

        var serviceTokens = words.Where(w => w.Left >= 82 && w.Left < 130).OrderBy(w => w.Left).ToList();
        var dateToken = serviceTokens.LastOrDefault()?.Text;
        var groupWord = words.FirstOrDefault(w => w.Left >= 415 && w.Left < 455 && Regex.IsMatch(w.Text, @"^[A-Z]{2}-[A-Z0-9]+$"));
        procedure = new ParsedProcedure
        {
            RenderingProviderId = words[0].Left < 80 && Regex.IsMatch(words[0].Text, @"^\d{8,12}$") ? words[0].Text : null,
            DayMonth = serviceTokens.FirstOrDefault()?.Text,
            DateOfService = dateToken,
            DateOfServiceParsed = ServiceDateParser.Parse(dateToken),
            POS = posWord?.Text,
            NOS = WordAt(words, 155, 178)?.Text,
            ProcedureCode = procWord.Text,
            Modifiers = NullIfEmpty(string.Join(" ", words.Where(w => w.Left > procWord.Right && w.Left < 255).Select(w => w.Text))),
            Billed = MoneyAt(words, 250, 300),
            Allowed = MoneyAt(words, 300, 340),
            Deductible = MoneyAt(words, 340, 380),
            CoInsurance = MoneyAt(words, 380, 420),
            ProviderPaid = MoneyAt(words, 500, 550)
        };
        if (groupWord != null)
        {
            var group = new ParsedGrp { GRPCode = groupWord.Text, RcAmt = MoneyAt(words, 450, 500), Remark = groupWord.Text };
            procedure.GrpRows.Add(group);
            ApplyGroupAmount(procedure, group);
        }
        return true;
    }

    private static bool TryParseStandaloneGroup(TextLine line, out ParsedGrp group)
    {
        group = null!;
        if (line.Words.Count < 2 || line.Words[0].Left < 410) return false;
        if (!Regex.IsMatch(line.Words[0].Text, @"^[A-Z]{2}-[A-Z0-9]+$")) return false;
        if (!TryMoney(line.Words[1].Text, out var amount)) return false;
        group = new ParsedGrp { GRPCode = line.Words[0].Text, RcAmt = amount, Remark = Normalize(line.Text) };
        return true;
    }

    private static void ApplyGroupAmount(ParsedProcedure procedure, ParsedGrp group)
    {
        var parts = group.GRPCode?.Split('-', 2);
        var prefix = parts?.FirstOrDefault()?.ToUpperInvariant();
        var reason = parts?.ElementAtOrDefault(1);
        if (prefix == "PR")
        {
            procedure.PatientResponsibility = (procedure.PatientResponsibility ?? 0m) + (group.RcAmt ?? 0m);
            if (reason == "3") procedure.Copay = (procedure.Copay ?? 0m) + (group.RcAmt ?? 0m);
        }
        else if (prefix == "CO") procedure.ProviderDiscount = (procedure.ProviderDiscount ?? 0m) + (group.RcAmt ?? 0m);
        else if (prefix == "OA") procedure.OtherAdjustments = (procedure.OtherAdjustments ?? 0m) + (group.RcAmt ?? 0m);
    }

    private static void ParsePatientTotals(TextLine line, ParsedPatient patient)
    {
        patient.PatientResponsibility = MoneyAt(line.Words, 90, 150);
        patient.Billed = MoneyAt(line.Words, 250, 300);
        patient.Allowed = MoneyAt(line.Words, 300, 340);
        patient.Deductible = MoneyAt(line.Words, 340, 380);
        patient.CoInsurance = MoneyAt(line.Words, 380, 420);
        patient.RcAmount = MoneyAt(line.Words, 450, 500);
        patient.ProviderPaid = MoneyAt(line.Words, 500, 550);
        patient.ProviderDiscount = patient.Procedures.Sum(p => p.ProviderDiscount ?? 0m);
        patient.OtherAdjustments = patient.Procedures.Sum(p => p.OtherAdjustments ?? 0m);
    }

    private static void ParsePatientAdjustments(TextLine line, ParsedPatient patient)
    {
        patient.Interest = MoneyAt(line.Words, 250, 310);
        patient.LateFiling = MoneyAt(line.Words, 415, 470);
        patient.Net = MoneyAt(line.Words, 490, 550);
    }

    private static ParsedDocumentTotals? ParseDocumentTotals(TextLine line)
    {
        var words = line.Words;
        var claimWord = WordAt(words, 80, 130);
        if (claimWord == null || !int.TryParse(claimWord.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var claims)) return null;
        return new ParsedDocumentTotals
        {
            ClaimCount = claims,
            Billed = MoneyAt(words, 135, 190),
            Allowed = MoneyAt(words, 190, 240),
            Deductible = MoneyAt(words, 240, 290),
            CoInsurance = MoneyAt(words, 290, 340),
            RC = MoneyAt(words, 340, 400),
            ProviderPaid = MoneyAt(words, 400, 450),
            Adjustment = MoneyAt(words, 450, 500),
            CheckAmount = MoneyAt(words, 500, 550)
        };
    }

    private static WordBox? WordAt(IReadOnlyList<WordBox> words, double minX, double maxX) =>
        words.FirstOrDefault(w => w.Left >= minX && w.Left < maxX);

    private static decimal? MoneyAt(IReadOnlyList<WordBox> words, double minX, double maxX)
    {
        var word = words.FirstOrDefault(w => w.Left >= minX && w.Left < maxX && IsMoney(w.Text));
        return word != null && TryMoney(word.Text, out var value) ? value : null;
    }

    private static bool IsMoney(string value) => TryMoney(value, out _);

    private static bool TryMoney(string value, out decimal amount)
    {
        var text = value.Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal).Trim();
        var negative = text.StartsWith('(') && text.EndsWith(')');
        text = text.Trim('(', ')');
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount)) return false;
        if (negative) amount = -amount;
        return true;
    }

    private static string JoinWords(TextLine line, double minX, double maxX) =>
        Normalize(string.Join(" ", line.Words.Where(w => w.Left >= minX && w.Left < maxX).Select(w => w.Text)));

    private static string? MatchValue(string text, string pattern)
    {
        var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static int FindIndex(IReadOnlyList<TextLine> lines, Func<TextLine, bool> predicate)
    {
        for (var index = 0; index < lines.Count; index++) if (predicate(lines[index])) return index;
        return -1;
    }

    /// <summary>
    /// Keep the compact token parse when it reads more claim lines than the X-position path.
    /// Coordinate parsing can accept a partial Availity row and then skip the legacy fallback.
    /// </summary>
    private static void PreferCompactLayoutWhenRicher(IReadOnlyList<PdfPageLines> pages, ParsedEobHeader header)
    {
        var coordinatePatients = header.Patients.ToList();
        var coordinateTotals = header.DocumentTotals;
        var coordinateProcedures = coordinatePatients.Sum(patient => patient.Procedures.Count);

        header.Patients.Clear();
        header.DocumentTotals = null;
        ParseCompactTextLayout(pages, header);

        var compactProcedures = header.Patients.Sum(patient => patient.Procedures.Count);
        var compactPatients = header.Patients.Count;
        var useCompact = compactPatients > coordinatePatients.Count
            || compactProcedures > coordinateProcedures
            || (compactProcedures == coordinateProcedures && compactPatients > 0 && coordinateProcedures == 0);

        if (!useCompact)
        {
            header.Patients.Clear();
            header.Patients.AddRange(coordinatePatients);
            header.DocumentTotals = coordinateTotals ?? header.DocumentTotals;
        }
        else if (header.DocumentTotals == null)
        {
            header.DocumentTotals = coordinateTotals;
        }
    }

    private static ParsedDocumentTotals? BuildTotalsFromPatients(ParsedEobHeader header)
    {
        if (header.Patients.Count == 0) return null;
        var procedures = header.Patients.SelectMany(patient => patient.Procedures).ToList();
        if (procedures.Count == 0 && header.Patients.All(patient => patient.ProviderPaid == null && patient.Billed == null))
            return null;

        return new ParsedDocumentTotals
        {
            ClaimCount = header.Patients.Count,
            Billed = header.Patients.Sum(patient => patient.Billed ?? patient.Procedures.Sum(proc => proc.Billed ?? 0m)),
            Allowed = header.Patients.Sum(patient => patient.Allowed ?? patient.Procedures.Sum(proc => proc.Allowed ?? 0m)),
            Deductible = header.Patients.Sum(patient => patient.Deductible ?? 0m),
            CoInsurance = header.Patients.Sum(patient => patient.CoInsurance ?? 0m),
            ProviderPaid = header.Patients.Sum(patient => patient.ProviderPaid ?? patient.Procedures.Sum(proc => proc.ProviderPaid ?? 0m)),
            CheckAmount = header.Patients.Sum(patient => patient.Net ?? patient.ProviderPaid ?? 0m)
        };
    }

    private static string LineText(TextLine line) =>
        Normalize(line.Words.Count > 0
            ? string.Join(" ", line.Words.Select(word => word.Text))
            : line.Text);

    private static string Normalize(string value) => Regex.Replace(value.Trim(), @"\s+", " ");
    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

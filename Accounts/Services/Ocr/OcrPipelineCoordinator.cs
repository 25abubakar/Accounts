using Accounts.DTOs;
using Accounts.Services.Ocr.Interfaces;
using Microsoft.Extensions.Logging;

namespace Accounts.Services.Ocr;

public sealed class OcrPipelineCoordinator
{
    private readonly IAvailityEobParser _availityParser;
    private readonly ICcaEobParser _ccaParser;
    private readonly ILaSalleEobParser _laSalleParser;
    private readonly IAllCareEobParser _allCareParser;
    private readonly IZelisFormat1EobParser _zelisParser;
    private readonly IHealthNetDocumentParser _healthNetParser;
    private readonly IOcrDocumentStore _store;
    private readonly IEobReceiptService _receipt;
    private readonly IEobClaimPostingService _posting;
    private readonly HealthNetClaimPostingService _healthNetPosting;
    private readonly ILogger<OcrPipelineCoordinator> _logger;

    public OcrPipelineCoordinator(
        IAvailityEobParser availityParser,
        ICcaEobParser ccaParser,
        ILaSalleEobParser laSalleParser,
        IAllCareEobParser allCareParser,
        IZelisFormat1EobParser zelisParser,
        IHealthNetDocumentParser healthNetParser,
        IOcrDocumentStore store,
        IEobReceiptService receipt,
        IEobClaimPostingService posting,
        HealthNetClaimPostingService healthNetPosting,
        ILogger<OcrPipelineCoordinator> logger)
    {
        _availityParser = availityParser;
        _ccaParser = ccaParser;
        _laSalleParser = laSalleParser;
        _allCareParser = allCareParser;
        _zelisParser = zelisParser;
        _healthNetParser = healthNetParser;
        _store = store;
        _receipt = receipt;
        _posting = posting;
        _healthNetPosting = healthNetPosting;
        _logger = logger;
    }

    public async Task<OcrUploadResult> ProcessAvailityAsync(
        byte[] pdfBytes,
        string fileName,
        int orgId,
        string? userId,
        CancellationToken ct = default)
    {
        try
        {
            var parsed = _availityParser.Parse(pdfBytes);
            EnsureStructuredResult(parsed, fileName, "Availity");
            EnsureCheckIdentity(parsed, fileName);
            var checkNo = parsed.CheckEFT ?? "";
            var (uploadId, isAlreadyExist, duplicateBlocked) = await ResolveOcrUploadAsync(
                pdfBytes, fileName, parsed, checkNo, "AVAILITY Docs", orgId, userId, ct);
            if (duplicateBlocked)
            {
                return DuplicateUploadResult(fileName, checkNo);
            }

            var amount = parsed.DocumentTotals?.ProviderPaid ?? parsed.DocumentTotals?.CheckAmount ?? 0;
            if (amount > 0 && !string.IsNullOrWhiteSpace(checkNo))
            {
                await _receipt.WriteReceiptAsync(
                    checkNo,
                    parsed.InsuranceName ?? "Availity",
                    amount,
                    parsed.StatementDateParsed ?? DateTime.UtcNow,
                    parsed.Attachment ?? fileName,
                    orgId,
                    userId,
                    ct);
            }

            var postResult = await _posting.PostAsync(parsed, uploadId, "AVAILITY", orgId, userId, ct);
            AppendNoPostWarning(postResult);

            return new OcrUploadResult
            {
                Success = true,
                Status = ResolvePostingStatus(postResult),
                IsAlreadyExist = isAlreadyExist,
                SavedDocumentId = uploadId,
                CheckEFT = checkNo,
                FileName = fileName,
                PostedClaimCount = postResult.PostedCount,
                SkippedClaimCount = postResult.SkippedCount,
                Warnings = postResult.Warnings
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process Availity PDF {FileName}", fileName);
            return new OcrUploadResult
            {
                Success = false,
                FileName = fileName,
                Error = ex.Message
            };
        }
    }

    public async Task<OcrUploadResult> ProcessCcaAsync(
        byte[] pdfBytes,
        string fileName,
        int orgId,
        string? userId,
        CancellationToken ct = default)
    {
        try
        {
            var parsed = _ccaParser.Parse(pdfBytes);
            EnsureStructuredResult(parsed, fileName, "CCA");
            EnsureCheckIdentity(parsed, fileName);
            var checkNo = parsed.CheckEFT ?? "";
            var (uploadId, isAlreadyExist, duplicateBlocked) = await ResolveOcrUploadAsync(
                pdfBytes, fileName, parsed, checkNo, "CCA Docs", orgId, userId, ct);
            if (duplicateBlocked)
            {
                return DuplicateUploadResult(fileName, checkNo);
            }
            var amount = parsed.DocumentTotals?.ProviderPaid ?? parsed.DocumentTotals?.CheckAmount ?? 0;
            if (amount > 0 && !string.IsNullOrWhiteSpace(checkNo))
            {
                await _receipt.WriteReceiptAsync(
                    checkNo,
                    parsed.InsuranceName ?? "CCA",
                    amount,
                    parsed.StatementDateParsed ?? DateTime.UtcNow,
                    parsed.Attachment ?? fileName,
                    orgId,
                    userId,
                    ct);
            }

            var postResult = await _posting.PostAsync(parsed, uploadId, "CCA", orgId, userId, ct);
            AppendNoPostWarning(postResult);

            return new OcrUploadResult
            {
                Success = true,
                Status = ResolvePostingStatus(postResult),
                IsAlreadyExist = isAlreadyExist,
                SavedDocumentId = uploadId,
                CheckEFT = checkNo,
                FileName = fileName,
                PostedClaimCount = postResult.PostedCount,
                SkippedClaimCount = postResult.SkippedCount,
                Warnings = postResult.Warnings
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process CCA PDF {FileName}", fileName);
            return new OcrUploadResult
            {
                Success = false,
                FileName = fileName,
                Error = ex.Message
            };
        }
    }

    public async Task<OcrUploadResult> ProcessLaSalleAsync(
        byte[] pdfBytes,
        string fileName,
        int orgId,
        string? userId,
        CancellationToken ct = default)
    {
        try
        {
            var parsed = _laSalleParser.Parse(pdfBytes);
            EnsureStructuredResult(parsed, fileName, "LaSalle");
            EnsureCheckIdentity(parsed, fileName);
            var checkNo = parsed.CheckEFT ?? "";
            var (uploadId, isAlreadyExist, duplicateBlocked) = await ResolveOcrUploadAsync(
                pdfBytes, fileName, parsed, checkNo, "Lassale Docs", orgId, userId, ct);
            if (duplicateBlocked)
            {
                return DuplicateUploadResult(fileName, checkNo);
            }

            var amount = parsed.DocumentTotals?.ProviderPaid ?? parsed.DocumentTotals?.CheckAmount ?? 0;
            if (amount > 0 && !string.IsNullOrWhiteSpace(checkNo))
            {
                await _receipt.WriteReceiptAsync(
                    checkNo,
                    parsed.InsuranceName ?? "LaSalle",
                    amount,
                    parsed.StatementDateParsed ?? DateTime.UtcNow,
                    parsed.Attachment ?? fileName,
                    orgId,
                    userId,
                    ct);
            }

            var postResult = await _posting.PostAsync(parsed, uploadId, "LASALLE", orgId, userId, ct);
            AppendNoPostWarning(postResult);

            return new OcrUploadResult
            {
                Success = true,
                Status = ResolvePostingStatus(postResult),
                IsAlreadyExist = isAlreadyExist,
                SavedDocumentId = uploadId,
                CheckEFT = checkNo,
                FileName = fileName,
                PostedClaimCount = postResult.PostedCount,
                SkippedClaimCount = postResult.SkippedCount,
                Warnings = postResult.Warnings
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process LaSalle PDF {FileName}", fileName);
            return new OcrUploadResult
            {
                Success = false,
                FileName = fileName,
                Error = ex.Message
            };
        }
    }

    public Task<AllCareParseResult> ProcessAllCareAsync(
        byte[] pdfBytes,
        string fileName,
        CancellationToken ct = default)
    {
        try
        {
            // Rule: All Care only reads the PDF and returns parse. Zero DB writes!
            var parsed = _allCareParser.Parse(pdfBytes);
            EnsureStructuredResult(parsed, fileName, "All Care");
            return Task.FromResult(new AllCareParseResult
            {
                Success = true,
                FileName = fileName,
                ParsedData = parsed
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse All Care PDF {FileName}", fileName);
            return Task.FromResult(new AllCareParseResult
            {
                Success = false,
                FileName = fileName,
                Error = ex.Message
            });
        }
    }

    public async Task<OcrUploadResult> ProcessZelisAsync(
        byte[] pdfBytes,
        string fileName,
        int orgId,
        string? userId,
        CancellationToken ct = default)
    {
        try
        {
            var parsed = _zelisParser.Parse(pdfBytes);
            EnsureStructuredResult(parsed, fileName, "Zelis");
            EnsureCheckIdentity(parsed, fileName);
            var checkNo = parsed.CheckEFT ?? "";
            var (uploadId, isAlreadyExist, duplicateBlocked) = await ResolveOcrUploadAsync(
                pdfBytes, fileName, parsed, checkNo, "Zelis Docs", orgId, userId, ct);
            if (duplicateBlocked)
            {
                return DuplicateUploadResult(fileName, checkNo);
            }

            var amount = parsed.DocumentTotals?.ProviderPaid ?? parsed.DocumentTotals?.CheckAmount ?? 0;
            if (amount > 0 && !string.IsNullOrWhiteSpace(checkNo))
            {
                await _receipt.WriteReceiptAsync(
                    checkNo,
                    parsed.InsuranceName ?? "Zelis",
                    amount,
                    parsed.StatementDateParsed ?? DateTime.UtcNow,
                    parsed.Attachment ?? fileName,
                    orgId,
                    userId,
                    ct);
            }

            var postResult = await _posting.PostAsync(parsed, uploadId, "ZELIS", orgId, userId, ct);
            AppendNoPostWarning(postResult);

            return new OcrUploadResult
            {
                Success = true,
                Status = ResolvePostingStatus(postResult),
                IsAlreadyExist = isAlreadyExist,
                SavedDocumentId = uploadId,
                CheckEFT = checkNo,
                FileName = fileName,
                PostedClaimCount = postResult.PostedCount,
                SkippedClaimCount = postResult.SkippedCount,
                Warnings = postResult.Warnings
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process Zelis PDF {FileName}", fileName);
            return new OcrUploadResult
            {
                Success = false,
                FileName = fileName,
                Error = ex.Message
            };
        }
    }

    public async Task<HealthNetFileResult> ProcessHealthNetAsync(
        byte[] pdfBytes,
        string fileName,
        int orgId,
        string? userId,
        CancellationToken ct = default)
    {
        try
        {
            var parsed = _healthNetParser.Parse(pdfBytes);
            EnsureStructuredResult(parsed, fileName, "Health Net");
            EnsureCheckIdentity(parsed, fileName);
            var checkNo = parsed.CheckEFT ?? "";

            var (uploadId, _, duplicateBlocked) = await ResolveOcrUploadAsync(
                pdfBytes, fileName, parsed, checkNo, "HEALTH NET Docs", orgId, userId, ct);
            if (duplicateBlocked)
            {
                return new HealthNetFileResult
                {
                    FileName = fileName,
                    Status = "Failed",
                    Error = OcrEobDuplicatePolicy.DuplicateUploadMessage
                };
            }

            // Receipt
            var amount = parsed.DocumentTotals?.ProviderPaid ?? parsed.DocumentTotals?.CheckAmount ?? 0;
            if (amount > 0 && !string.IsNullOrWhiteSpace(checkNo))
            {
                await _receipt.WriteHealthNetReceiptAsync(
                    checkNo,
                    parsed.InsuranceName,
                    amount,
                    parsed.StatementDateParsed ?? DateTime.UtcNow,
                    parsed.Attachment ?? fileName,
                    orgId,
                    userId,
                    ct);
            }

            // 2. Transaction 2: Health Net Claim Posting
            // If posting fails, OCR save is preserved!
            try
            {
                var postResult = await _healthNetPosting.PostAsync(parsed, uploadId, orgId, userId, ct);
                postResult.FileName = fileName;
                postResult.SavedDocumentId = uploadId;
                return postResult;
            }
            catch (Exception postEx)
            {
                _logger.LogError(postEx, "Health Net posting failed for {FileName}, but OCR was saved as Id {UploadId}", fileName, uploadId);
                return new HealthNetFileResult
                {
                    FileName = fileName,
                    SavedDocumentId = uploadId,
                    Status = "Failed",
                    Error = $"Claim posting failed: {postEx.Message}. Document saved as ID {uploadId}.",
                    Warnings = [$"Document was successfully uploaded (ID {uploadId}), but claims posting encountered an error: {postEx.Message}"]
                };
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process Health Net PDF {FileName}", fileName);
            return new HealthNetFileResult
            {
                FileName = fileName,
                Status = "Failed",
                Error = ex.Message
            };
        }
    }

    private async Task<(int UploadId, bool IsCorrection, bool DuplicateBlocked)> ResolveOcrUploadAsync(
        byte[] pdfBytes,
        string fileName,
        ParsedEobHeader parsed,
        string checkNo,
        string source,
        int orgId,
        string? userId,
        CancellationToken ct)
    {
        var existing = await _store.FindExistingCheckAsync(checkNo, source, orgId, ct);
        if (existing == null)
        {
            var uploadId = await _store.SaveNewDocumentAsync(pdfBytes, fileName, parsed, orgId, userId, ct);
            return (uploadId, false, false);
        }

        var incomingAmount = OcrEobDuplicatePolicy.GetDocumentAmount(parsed);
        if (OcrEobDuplicatePolicy.IsExactDuplicate(
                existing.EobDate, existing.TotPaidAmt, parsed.StatementDate, incomingAmount))
        {
            return (0, true, true);
        }

        if (existing.UploadId <= 0)
        {
            var uploadId = await _store.SaveNewDocumentAsync(pdfBytes, fileName, parsed, orgId, userId, ct);
            return (uploadId, false, false);
        }

        var updatedId = await _store.UpsertDocumentAsync(
            pdfBytes, fileName, parsed, existing.HeaderId, existing.UploadId, orgId, userId, ct);
        return (updatedId, true, false);
    }

    private static void AppendNoPostWarning(PostingResult postResult)
    {
        if (postResult.PostedCount == 0 && postResult.SkippedCount > 0 &&
            !postResult.Warnings.Any(w => w.Contains("No billed line match", StringComparison.OrdinalIgnoreCase)))
        {
            postResult.Warnings.Insert(0,
                "The PDF was saved but no lines were posted to billing. Confirm account number, DOS, CPT, and policy match existing claims.");
        }
    }

    private static string ResolvePostingStatus(PostingResult postResult)
    {
        if (postResult.PostedCount == 0)
            return "NeedsReview";
        return postResult.SkippedCount > 0 ? "Partial" : "Successful";
    }

    private static OcrUploadResult DuplicateUploadResult(string fileName, string checkNo) => new()
    {
        Success = false,
        IsAlreadyExist = true,
        FileName = fileName,
        CheckEFT = checkNo,
        Error = OcrEobDuplicatePolicy.DuplicateUploadMessage
    };

    private static void EnsureCheckIdentity(ParsedEobHeader parsed, string fileName)
    {
        if (string.IsNullOrWhiteSpace(parsed.CheckEFT))
            throw new InvalidDataException($"The payer check/EFT number could not be read from '{Path.GetFileName(fileName)}'. No data was saved.");
    }

    private static void EnsureStructuredResult(ParsedEobHeader parsed, string fileName, string payer)
    {
        var safeName = Path.GetFileName(fileName);
        if (parsed.Patients.Count == 0)
            throw new InvalidDataException($"{payer} PDF '{safeName}' contains no readable claims. No data was saved or posted.");
        if (!parsed.Patients.SelectMany(x => x.Procedures).Any())
            throw new InvalidDataException($"{payer} PDF '{safeName}' contains no readable service lines. No data was saved or posted.");
        if (parsed.DocumentTotals == null)
            throw new InvalidDataException($"{payer} PDF '{safeName}' contains no readable document totals. No data was saved or posted.");
    }
}


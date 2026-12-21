namespace Accounts.Services;

/// <summary>
/// Negative attachment ids returned by <see cref="Services.Services.RoznamchaService.ListAttachmentsAsync"/>.
/// Entry-column legacy files use <c>-entryId</c>. Legacy <c>tblDocumentsProcess</c> rows use
/// <see cref="EncodeDocumentProcess"/> so download authorization can resolve the parent entry.
/// </summary>
public static class RoznamchaLegacyAttachmentIds
{
    public const long DocumentProcessBase = 2_000_000_000L;

    public static long EncodeDocumentProcess(int documentProcessId) =>
        -(DocumentProcessBase + documentProcessId);

    public static bool TryDecodeDocumentProcess(long attachmentId, out int documentProcessId)
    {
        documentProcessId = 0;
        if (attachmentId >= 0 || attachmentId > -DocumentProcessBase)
            return false;
        var decoded = (int)(-attachmentId - DocumentProcessBase);
        if (decoded <= 0)
            return false;
        documentProcessId = decoded;
        return true;
    }
}
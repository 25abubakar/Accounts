namespace Accounts.Services.Services;

/// <summary>
/// Payment/Receipt grid status. Deleted and bank-settled flags win. A stored
/// process status is kept. Blank or attendance IDs fall back to the latest
/// valid process-log status, then Approved or Entered.
/// </summary>
public static class RozListStatusResolver
{
    public static int Resolve(
        bool isDeleted,
        bool isSettled,
        bool isApproved,
        int? enterStatusId,
        IReadOnlySet<int> processStatusIds,
        int? latestValidLogStatusId,
        int? lastOpenLogStatusId,
        int enteredStatusId,
        int approvedStatusId,
        int settledStatusId,
        int deletedStatusId)
    {
        if (isDeleted)
            return deletedStatusId;
        if (isSettled)
            return settledStatusId;
        if (enterStatusId is int stored && processStatusIds.Contains(stored))
            return stored;
        if (latestValidLogStatusId is int latest
            && processStatusIds.Contains(latest)
            && latest != settledStatusId)
            return latest;
        if (lastOpenLogStatusId is int open
            && processStatusIds.Contains(open)
            && open != settledStatusId)
            return open;
        return isApproved ? approvedStatusId : enteredStatusId;
    }
}

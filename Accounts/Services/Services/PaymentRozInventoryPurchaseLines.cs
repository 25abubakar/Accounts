using System.Text.Json;
using Accounts.DTOs;

namespace Accounts.Services.Services;

internal sealed class PaymentRozInventoryPurchaseLineState
{
    public int ChartAccountId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string? ProductCode { get; set; }
    public decimal Quantity { get; set; }
    public long? StockReceiptId { get; set; }
    public long? PlatformBatchId { get; set; }
    public int? PlatformId { get; set; }
    public string? PlatformName { get; set; }
}

internal static class PaymentRozInventoryPurchaseLines
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static IReadOnlyList<PaymentRozInventoryPurchaseLineState> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<PaymentRozInventoryPurchaseLineState>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string Serialize(IReadOnlyList<PaymentRozInventoryPurchaseLineState> lines) =>
        JsonSerializer.Serialize(lines, JsonOptions);

    public static PaymentRozInventoryPurchaseLineDto ToDto(PaymentRozInventoryPurchaseLineState line) =>
        new()
        {
            ChartAccountId = line.ChartAccountId,
            ProductName = line.ProductName,
            ProductCode = line.ProductCode,
            Quantity = line.Quantity,
            StockReceiptId = line.StockReceiptId,
            PlatformId = line.PlatformId,
            PlatformName = line.PlatformName,
        };
}
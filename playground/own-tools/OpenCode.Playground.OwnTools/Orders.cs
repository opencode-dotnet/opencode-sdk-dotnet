using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCode.Sdk;

namespace OpenCode.Playground.OwnTools;

/// <summary>What only this program knows: the orders in its memory. The agent reaches them through one tool.</summary>
internal static partial class Orders
{
    private static readonly Order[] All =
    [
        new("A-1001", "Ada", "Desk lamp", DaysLate: 0),
        new("A-1002", "Grace", "Office chair", DaysLate: 6),
        new("A-1003", "Linus", "Keyboard", DaysLate: 2),
    ];

    public static ClientMcpTool Tool { get; } = new()
    {
        Name = "find_orders",
        Description = "Lists the shop's orders that are late by at least the given number of days.",
        InputSchema = ClientMcpSchema.FromType(OrdersJson.Default.Query),
        Handler = static (arguments, _) =>
        {
            var query = arguments.Deserialize(OrdersJson.Default.Query)!;
            var found = All.Where(order => order.DaysLate >= query.MinDaysLate).ToArray();
            Console.WriteLine($"[your code] find_orders({arguments.GetRawText()}) returns {string.Join(", ", found.Select(static order => order.Id))}");
            return Task.FromResult(new ClientMcpToolResult
            {
                Content = [ClientMcpContent.FromText(JsonSerializer.Serialize(found, OrdersJson.Default.OrderArray))],
            });
        },
    };

    internal sealed record Order(string Id, string Customer, string Item, int DaysLate);

    internal sealed record Query([property: Description("0 lists every order.")] int MinDaysLate);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Query))]
    [JsonSerializable(typeof(Order[]))]
    private sealed partial class OrdersJson : JsonSerializerContext;
}

using System.Xml.Linq;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenCode.Playground.Hq.Features.Sessions;
using OpenCode.Playground.Hq.Tests.Features.Sessions.Support;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Playground.Hq.Tests.Features.Sessions;

public sealed class PermissionAskTests
{
    private static readonly IReadOnlyList<string> SaveTargets = ["src/*", "docs/*"];

    [Test]
    [Arguments(false, false, null)]
    [Arguments(false, false, false)]
    [Arguments(false, false, true)]
    [Arguments(false, true, null)]
    [Arguments(false, true, false)]
    [Arguments(false, true, true)]
    [Arguments(true, false, null)]
    [Arguments(true, false, false)]
    [Arguments(true, false, true)]
    [Arguments(true, true, null)]
    [Arguments(true, true, false)]
    [Arguments(true, true, true)]
    public async Task PermissionAsk_Should_Offer_Allow_Always_Only_When_The_Server_Lists_Save_Targets(
        bool fromEvent, bool showSession, bool? hasSaveTargets)
    {
        var save = hasSaveTargets switch
        {
            null => null,
            false => [],
            true => SaveTargets,
        };
        var item = fromEvent
            ? NeedsYouItem.FromAsked(new PermissionAskedData { Id = "ask", SessionId = "ses_0", Action = "edit", Resources = ["file"], Save = save })
            : NeedsYouItem.FromPermission(new PermissionRequest { Id = "ask", SessionId = "ses_0", Action = "edit", Resources = ["file"], Save = save });
        await using var scenario = new BoardScenario();
        await scenario.StartAsync();

        var buttons = await RenderButtonsAsync(scenario.Board, item, showSession);

        string[] expected = hasSaveTargets == true ? ["Deny", "Allow always", "Approval options", "menu: Allow once"] : ["Deny", "Allow once"];
        await Assert.That(buttons).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    /// <summary>The buttons in their order, each by the name a reader hears; what is in the menu says so.</summary>
    private static async Task<IReadOnlyList<string>> RenderButtonsAsync(SessionBoard board, NeedsYouItem item, bool showSession)
    {
        await using var services = new ServiceCollection().AddLogging().AddSingleton(board).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<PermissionAsk>(
            ParameterView.FromDictionary(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [nameof(PermissionAsk.Item)] = item,
                [nameof(PermissionAsk.ShowSession)] = showSession,
            }))).ToHtmlString());
        return [.. XElement.Parse(html).Descendants("button").Select(static button =>
            ((string?)button.Attribute("role") == "menuitem" ? "menu: " : string.Empty) + ((string?)button.Attribute("aria-label") ?? button.Value))];
    }
}

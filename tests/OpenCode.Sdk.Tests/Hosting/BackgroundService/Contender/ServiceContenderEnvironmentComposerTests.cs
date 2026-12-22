using System.Collections;
using OpenCode.Sdk.Internal;
using TUnit.Assertions.Enums;

namespace OpenCode.Sdk.Tests.Hosting.BackgroundService.Contender;

/// <summary>
/// The environment a contender starts with drops the AppImage variables this process inherited, as
/// opencode v2.6.6 does (<c>packages/client/src/service-contender.ts:17,33</c>).
/// </summary>
public sealed class ServiceContenderEnvironmentComposerTests
{
    [Test]
    public async Task Overlay_Should_Drop_Inherited_AppImage_Variables_And_Keep_The_Callers_Own()
    {
        var inherited = new Hashtable(StringComparer.Ordinal)
        {
            ["APPIMAGE"] = "/a/x.AppImage",
            ["APPDIR"] = "/tmp/.mount_x",
            ["ARGV0"] = "x.AppImage",
            ["OWD"] = "/home/u",
            ["OCSDK_UNRELATED"] = "keep",
        };
        var overlay = new Dictionary<string, string?>(StringComparer.Ordinal);

        var inheritedOnly = ServiceContenderEnvironmentComposer.Resolve(ServiceContenderEnvironmentComposer.Overlay(inherited, overlay));
        overlay["APPDIR"] = "caller";
        var withCallers = ServiceContenderEnvironmentComposer.Resolve(ServiceContenderEnvironmentComposer.Overlay(inherited, overlay));

        await Assert.That(inheritedOnly).IsEquivalentTo(
            [new KeyValuePair<string, string>("OCSDK_UNRELATED", "keep")], CollectionOrdering.Matching);
        await Assert.That(withCallers.OrderBy(static entry => entry.Key, StringComparer.Ordinal)).IsEquivalentTo(
            [new KeyValuePair<string, string>("APPDIR", "caller"), new KeyValuePair<string, string>("OCSDK_UNRELATED", "keep")],
            CollectionOrdering.Matching);
    }
}

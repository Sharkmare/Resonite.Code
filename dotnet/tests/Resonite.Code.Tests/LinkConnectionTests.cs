using Resonite.Code.Catalogs;
using Resonite.Code.Link;

namespace Resonite.Code.Tests;

/// <summary>What a request does when the session goes away under it.</summary>
public sealed class LinkConnectionTests
{
    private static readonly TimeSpan PromptFailure = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ARequestFailsAtOnceWhenTheConnectionDropsUnderIt()
    {
        using var host = new FakeLinkHost(Catalog.Load(RepositoryPaths.TestCatalogPath)) { DropOnRequestType = "getSlot" };
        using var client = await LinkClient.Connect(host.Port, CancellationToken.None);

        var request = client.ReadSlotJson("Root");

        Assert.Same(request, await Task.WhenAny(request, Task.Delay(PromptFailure)));
        var exception = await Assert.ThrowsAsync<LinkException>(() => request);
        Assert.Contains("connection", exception.Message);
    }

    [Fact]
    public async Task ARequestOnADroppedConnectionFailsWithoutWaiting()
    {
        using var host = new FakeLinkHost(Catalog.Load(RepositoryPaths.TestCatalogPath)) { DropOnRequestType = "getSlot" };
        using var client = await LinkClient.Connect(host.Port, CancellationToken.None);
        await Assert.ThrowsAsync<LinkException>(() => client.ReadSlotJson("Root"));

        var later = client.ReadSlotJson("Root");

        Assert.Same(later, await Task.WhenAny(later, Task.Delay(PromptFailure)));
        await Assert.ThrowsAsync<LinkException>(() => later);
    }
}

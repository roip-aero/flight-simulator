using Microsoft.AspNetCore.SignalR;
using UavTrainer.Runtime;

namespace UavTrainer.Runtime.Tests;

sealed class CollectingHub : IHubContext<ClassHub>, IHubClients, IClientProxy
{
    public readonly List<(string Method, object? Arg)> Sent = new();
    public IHubClients Clients => this;
    public IGroupManager Groups => throw new NotSupportedException();
    public IClientProxy All => this;
    public Task SendCoreAsync(string method, object?[] args, CancellationToken ct = default)
    {
        Sent.Add((method, args[0]));
        return Task.CompletedTask;
    }
    public IClientProxy AllExcept(IReadOnlyList<string> excluded) => this;
    public IClientProxy Client(string id) => this;
    IClientProxy IHubClients<IClientProxy>.Clients(IReadOnlyList<string> ids) => this;
    public IClientProxy Group(string name) => this;
    public IClientProxy GroupExcept(string name, IReadOnlyList<string> excluded) => this;
    IClientProxy IHubClients<IClientProxy>.Groups(IReadOnlyList<string> names) => this;
    public IClientProxy User(string id) => this;
    public IClientProxy Users(IReadOnlyList<string> ids) => this;
}

public class LiveFeedTests
{
    [Fact]
    public async Task Sends_each_live_class_then_says_when_it_has_ended()
    {
        using var e = new Env();
        await using var registry = new ClassRegistry(e.Store, e.Factory, e.Effects);
        var hub = new CollectingHub();
        var feed = new ClassBroadcaster(registry, hub);
        var cls = e.NewClass(Env.Lesson());

        await feed.BroadcastAsync();
        Assert.Empty(hub.Sent);

        await registry.StartAsync(cls.Id);
        Assert.Equal(cls.Id, Assert.Single(registry.Live).ClassId);
        await feed.BroadcastAsync();
        var update = (LiveUpdate)Assert.Single(hub.Sent, x => x.Method == "live").Arg!;
        Assert.Equal([1, 2], update.Live.Gcs.Select(g => g.GcsNumber));
        Assert.Contains(update.Events, ev => ev.Kind == "class-started");

        await registry.EndAsync(cls.Id);
        hub.Sent.Clear();
        await feed.BroadcastAsync();
        await feed.BroadcastAsync();
        Assert.Equal(("ended", (object?)cls.Id), Assert.Single(hub.Sent));
    }
}
